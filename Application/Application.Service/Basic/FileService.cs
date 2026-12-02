using Application.Interface.Basic;
using Application.Model.Basic.File;
using Common;
using FileStorage;
using IdentifierGenerator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Repository;
using Repository.Database;
using SourceGenerator.Runtime.Attributes;
using System.Collections.Concurrent;

namespace Application.Service.Basic;

/// <summary>
/// 提供统一文件上传、访问、绑定和删除能力
/// </summary>
[RegisterService(typeof(IFileService), Lifetime = ServiceLifetime.Scoped)]
public class FileService(IdService idService, DatabaseContext db, IConfiguration configuration, IHttpClientFactory httpClientFactory, IFileStorage? fileStorage = null, ILogger<FileService>? logger = null) : IFileService, IDisposable
{
    private readonly ConcurrentStack<DirectoryInfo> downloadDirectories = new();

    /// <inheritdoc/>
    public async Task<(string Name, string StoragePath, string PhysicalPath)?> GetReadableFileAsync(long fileId, string rootPath, CancellationToken cancellationToken = default)
    {
        var file = await db.StoredFile.Where(t => t.Id == fileId)
            .Select(t => new { t.Name, t.Path, t.IsPublicRead })
            .FirstOrDefaultAsync(cancellationToken);

        if (file == null || (fileStorage != null && !file.IsPublicRead))
        {
            return null;
        }

        if (fileStorage == null)
        {
            return (file.Name, file.Path, Path.Combine(rootPath, file.Path));
        }

        var directory = Directory.CreateTempSubdirectory("NetEngine-download-");
        downloadDirectories.Push(directory);
        var downloadPath = Path.Combine(directory.FullName, "content");
        bool downloaded = await fileStorage.FileDownloadAsync(file.Path, downloadPath);
        cancellationToken.ThrowIfCancellationRequested();
        if (!downloaded)
        {
            throw new CustomException("文件下载失败");
        }

        return (file.Name, file.Path, downloadPath);
    }

    /// <summary>
    /// 响应发送结束后，清理本作用域下载的文件，包括未完整下载的文件。
    /// </summary>
    public void Dispose()
    {
        while (downloadDirectories.TryPop(out var directory))
        {
            try
            {
                directory.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger?.LogWarning(ex, "文件下载临时目录清理失败 {Directory}", directory.FullName);
            }
        }
    }

    /// <summary>
    /// 查询文件元数据供宿主生成文件或图片响应
    /// </summary>
    public async Task<FileInfoDto?> GetFileAsync(long fileId)
    {

        var file = await db.StoredFile.Where(t => t.Id == fileId).Select(t => new FileInfoDto
        {
            Id = t.Id,
            Name = t.Name,
            Length = t.Length,
            Sign = t.Sign,
            Path = t.Path
        }).FirstOrDefaultAsync();

        if (file != null)
        {
            file.LengthText = IOHelper.FileLengthToString(file.Length);
        }

        return file;

    }


    /// <summary>
    /// 文件上传
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="savePath">文件存储基础路径</param>
    /// <param name="uploadFile"></param>
    /// <returns></returns>
    public async Task<long> UploadFileAsync(long actorUserId, string savePath, UploadFileDto uploadFile)
    {
        var utcNow = DateTime.UtcNow;

        string basePath = Path.Combine("uploads", utcNow.ToString("yyyy"), utcNow.ToString("MM"), utcNow.ToString("dd"));

        string folderPath = Path.Combine(savePath, basePath);

        if (!Directory.Exists(folderPath))
        {
            Directory.CreateDirectory(folderPath);
        }

        var fileName = idService.GetId() + Path.GetExtension(uploadFile.FileName).ToLower();

        var filePath = Path.Combine(folderPath, fileName);

        var isSuccess = true;

        System.IO.File.Move(uploadFile.TempFilePath, filePath);

        long fileLength = new FileInfo(filePath).Length;

        if (fileStorage != null)
        {
            try
            {
                isSuccess = await fileStorage.FileUploadAsync(filePath, basePath, uploadFile.IsPublicRead, uploadFile.FileName);
            }
            finally
            {
                IOHelper.DeleteFile(filePath);
            }
        }

        if (isSuccess)
        {
            if (uploadFile.Key == default(long))
            {
                uploadFile.Key = null;
            }

            StoredFile f = new()
            {
                Id = idService.GetId(),
                Name = uploadFile.FileName,
                Length = fileLength,
                IsPublicRead = uploadFile.IsPublicRead,
                Path = Path.Combine(basePath, fileName).Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Table = uploadFile.Business,
                TableId = uploadFile.Key,
                Sign = uploadFile.Sign,
                CreateUserId = actorUserId
            };

            db.StoredFile.Add(f);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (fileStorage == null
                && ex.Entries.Count == 1 && ex.Entries[0].Entity == f
                && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable
                    or PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.NotNullViolation
                    or PostgresErrorCodes.CheckViolation or PostgresErrorCodes.UniqueViolation })
            {
                // 本地 Move 不覆盖已有文件；仅在数据库明确拒绝本条 INSERT 时回收本次新文件。
                db.Entry(f).State = EntityState.Detached;
                if (!IOHelper.DeleteFile(filePath))
                {
                    try
                    {
                        logger?.LogWarning("上传文件的元数据插入被拒绝，清理本地文件失败 {FilePath}", filePath);
                    }
                    catch (Exception)
                    {
                        // 日志提供器的异常不能覆盖数据库原始错误。
                    }
                }
                throw;
            }

            return f.Id;
        }


        throw new CustomException("文件上传失败");

    }


    /// <summary>
    /// 远程单文件上传接口
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="savePath">文件存储基础路径</param>
    /// <param name="remoteUploadFile"></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>文件ID</returns>
    public async Task<long> RemoteUploadFileAsync(long actorUserId, string savePath, RemoteUploadFileDto remoteUploadFile, CancellationToken cancellationToken = default)
    {

        var tempDirPath = Path.Combine(savePath, "temps");

        if (!Directory.Exists(tempDirPath))
        {
            Directory.CreateDirectory(tempDirPath);
        }

        var tempFileName = Guid.NewGuid().ToString() + Path.GetExtension(remoteUploadFile.FileName);

        var httpClient = httpClientFactory.CreateClient();

        string tempFilePath;

        try
        {
            tempFilePath = await httpClient.DownloadFileAsync(remoteUploadFile.FileUrl, tempDirPath, tempFileName, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new CustomException("远程文件下载失败", ex);
        }

        UploadFileDto uploadFile = new()
        {
            Business = remoteUploadFile.Business,
            Key = remoteUploadFile.Key,
            Sign = remoteUploadFile.Sign,
            IsPublicRead = remoteUploadFile.IsPublicRead,
            FileName = remoteUploadFile.FileName,
            TempFilePath = tempFilePath
        };

        return await UploadFileAsync(actorUserId, savePath, uploadFile);
    }


    /// <summary>
    /// 绑定本次上传的封面并软删除当前业务记录中明确移除的封面
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="business">业务领域</param>
    /// <param name="uploadKey">上传批次标识</param>
    /// <param name="businessId">正式业务记录标识</param>
    /// <param name="removedCoverFileIds">本次编辑移除的已保存封面标识</param>
    public async Task SyncCoverFilesAsync(long actorUserId, string business, long uploadKey, long businessId, IReadOnlyCollection<long> removedCoverFileIds)
    {

        var fileList = await db.StoredFile.Where(t => t.Table == business && t.Sign == "cover"
            && ((t.TableId == uploadKey && uploadKey != businessId && t.CreateUserId == actorUserId)
                || (t.TableId == businessId && removedCoverFileIds.Contains(t.Id)))).ToListAsync();
        var deleteTime = DateTimeOffset.UtcNow;

        foreach (var file in fileList)
        {
            if (file.TableId == businessId)
            {
                file.DeleteTime = deleteTime;
                file.DeleteUserId = actorUserId;
            }
            else
            {
                file.TableId = businessId;
            }
        }

    }


    /// <summary>
    /// 根据正文实际引用同步上传批次和正式业务记录中的正文文件
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="business">业务领域</param>
    /// <param name="uploadKey">上传批次标识</param>
    /// <param name="businessId">正式业务记录标识</param>
    /// <param name="referencedFileIds">正文实际引用的文件标识</param>
    /// <returns>保留的正文文件数量</returns>
    public async Task<int> SyncContentFilesAsync(long actorUserId, string business, long uploadKey, long businessId, IReadOnlyCollection<long> referencedFileIds)
    {

        var distinctFileIds = referencedFileIds.Distinct().ToHashSet();
        var fileList = await db.StoredFile.Where(t => t.Table == business && t.Sign.StartsWith("content-") && (t.TableId == businessId || (t.TableId == uploadKey && t.CreateUserId == actorUserId))).ToListAsync();
        var invalidFileIds = distinctFileIds.Except(fileList.Select(t => t.Id)).ToList();

        if (invalidFileIds.Count > 0)
        {
            throw new CustomException("正文包含无效或不属于当前文章的文件");
        }

        var deleteTime = DateTimeOffset.UtcNow;

        foreach (var file in fileList)
        {
            if (distinctFileIds.Contains(file.Id))
            {
                if (file.TableId == uploadKey)
                {
                    file.TableId = businessId;
                }
            }
            else
            {
                file.DeleteTime = deleteTime;
                file.DeleteUserId = actorUserId;
            }
        }

        return distinctFileIds.Count;

    }


    /// <summary>
    /// 软删除正式业务记录关联的全部文件
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="business">业务领域</param>
    /// <param name="businessId">正式业务记录标识</param>
    /// <returns>软删除文件数量</returns>
    public async Task<int> SoftDeleteBusinessFilesAsync(long actorUserId, string business, long businessId)
    {

        var fileList = await db.StoredFile.Where(t => t.Table == business && t.TableId == businessId).ToListAsync();
        var deleteTime = DateTimeOffset.UtcNow;

        foreach (var file in fileList)
        {
            file.DeleteTime = deleteTime;
            file.DeleteUserId = actorUserId;
        }

        return fileList.Count;

    }


    /// <summary>
    /// 通过文件ID获取文件静态访问路径
    /// </summary>
    /// <param name="fileId">文件ID</param>
    /// <param name="isInline">是否在浏览器中打开</param>
    /// <returns></returns>
    public async Task<string?> GetFileUrlAsync(long fileId, bool isInline = false)
    {

        var file = await db.StoredFile.Where(t => t.Id == fileId).Select(t => new { t.Path, t.IsPublicRead }).FirstOrDefaultAsync();
        if (file == null)
        {
            throw new CustomException("通过指定的文件ID未找到任何文件");
        }

        return BuildFileUrl(file.Path, file.IsPublicRead, isInline);

    }


    /// <summary>
    /// 使用现有文件元数据生成公开或私有访问地址
    /// </summary>
    private string BuildFileUrl(string path, bool isPublicRead, bool isInline)
    {

        if (isPublicRead || fileStorage == null)
        {
            var prefix = configuration["FileServerUrl"];
            return string.IsNullOrEmpty(prefix) ? path : $"{prefix.TrimEnd('/')}/{path.TrimStart('/')}";
        }

        return fileStorage.GetFileUrl(path, TimeSpan.FromMinutes(10), isInline)
            ?? throw new CustomException("文件临时授权地址获取失败");

    }


    /// <summary>
    /// 通过文件ID删除文件方法
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="id">文件ID</param>
    /// <returns></returns>
    public async Task<bool> DeleteFileAsync(long actorUserId, long id)
    {
        var file = await db.StoredFile.Where(t => t.Id == id).FirstOrDefaultAsync();

        if (file != null)
        {
            file.DeleteTime = DateTimeOffset.UtcNow;
            file.DeleteUserId = actorUserId;

            await db.SaveChangesAsync();

            return true;
        }
        else
        {
            return false;
        }
    }


    /// <summary>
    /// 获取文件列表
    /// </summary>
    /// <param name="business">业务领域</param>
    /// <param name="sign">标记</param>
    /// <param name="key">关联记录值</param>
    /// <param name="isGetUrl">是否获取url</param>
    /// <returns></returns>
    public async Task<List<FileInfoDto>> GetFileListAsync(string business, string? sign, long key, bool isGetUrl)
    {

        var rows = await ReadFileListAsync(business, sign, db.StoredFile.Where(t => t.TableId == key));
        return rows.Select(t => BuildFileInfo(t, isGetUrl)).ToList();

    }


    /// <summary>
    /// 一次查询多个业务记录的文件并保持每组文件顺序
    /// </summary>
    public async Task<Dictionary<long, List<FileInfoDto>>> GetFileListsAsync(string business, string? sign, IReadOnlyCollection<long> keys)
    {

        if (keys.Count == 0)
        {
            return [];
        }

        var rows = await ReadFileListAsync(business, sign,
            db.StoredFile.Where(t => t.TableId.HasValue && keys.Contains(t.TableId.Value)));
        var byKey = rows.ToLookup(t => t.Key);
        var result = new Dictionary<long, List<FileInfoDto>>();
        foreach (var key in keys)
        {
            if (byKey.Contains(key) && !result.ContainsKey(key))
            {
                result[key] = byKey[key].Select(t => BuildFileInfo(t, true)).ToList();
            }
        }

        return result;

    }


    /// <summary>
    /// 投影文件信息和生成访问地址所需字段
    /// </summary>
    private static Task<List<FileListRow>> ReadFileListAsync(string business, string? sign, IQueryable<StoredFile> query)
    {

        query = query.Where(t => t.Table == business);
        if (sign != null)
        {
            query = query.Where(t => t.Sign == sign);
        }

        return query.OrderBy(t => t.Sort).ThenBy(t => t.Id)
            .Select(t => new FileListRow(t.TableId, t.Id, t.Name, t.Length, t.Sign, t.Path, t.IsPublicRead))
            .ToListAsync();

    }


    /// <summary>
    /// 将文件投影转换为接口返回值
    /// </summary>
    private FileInfoDto BuildFileInfo(FileListRow row, bool isGetUrl)
    {

        return new FileInfoDto
        {
            Id = row.Id,
            Name = row.Name,
            Length = row.Length,
            LengthText = IOHelper.FileLengthToString(row.Length),
            Sign = row.Sign,
            Path = row.Path,
            Url = isGetUrl ? BuildFileUrl(row.Path, row.IsPublicRead, false) : null
        };

    }


    /// <summary>
    /// 文件列表和访问地址使用的只读字段
    /// </summary>
    private sealed record FileListRow(long? Key, long Id, string Name, long Length, string Sign, string Path, bool IsPublicRead);

}
