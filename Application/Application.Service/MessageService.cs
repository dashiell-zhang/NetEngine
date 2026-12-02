using Application.Interface;
using Application.Model.Message;
using FileStorage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Repository;
using SourceGenerator.Runtime.Attributes;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;

namespace Application.Service
{
    /// <summary>
    /// 消息服务
    /// </summary>
    [RegisterService(typeof(IMessageService), Lifetime = ServiceLifetime.Scoped)]
    public class MessageService(IHostEnvironment hostEnvironment, ILogger<MessageService> logger, DatabaseContext db, IFileStorage? fileStorage = null) : IMessageService
    {

        private readonly string rootPath = hostEnvironment.ContentRootPath;


        /// <summary>
        /// 发送邮件
        /// </summary>
        public async Task SendEmailAsync(SendEmailDto email)
        {

            var smtpServer = "";    //如：网易 smtp.qiye.163.com
            var accountName = "";
            var accountPassword = "";

            DirectoryInfo? tempDirectory = null;
            try
            {
                Dictionary<string, string> filePaths = [];
                if (email.FileIdList != null)
                {
                    var files = await db.StoredFile.Where(t => email.FileIdList.Contains(t.Id)).Select(t => new { t.Id, t.Name, t.Path }).ToListAsync();
                    foreach (var fileId in email.FileIdList)
                    {
                        var file = files.First(t => t.Id == fileId);
                        var localPath = Path.Combine(rootPath, file.Path);
                        if (fileStorage != null)
                        {
                            tempDirectory ??= Directory.CreateTempSubdirectory("NetEngine-mail-");
                            localPath = Path.Combine(tempDirectory.FullName, fileId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            if (!await fileStorage.FileDownloadAsync(file.Path, localPath))
                            {
                                logger.LogError("{FileId}文件下载失败", fileId);
                                throw new Exception(fileId + "文件下载失败");
                            }
                        }

                        filePaths.Add(localPath, file.Name);
                    }
                }

                using SmtpClient smtpClient = new(smtpServer, 587);
                smtpClient.Credentials = new NetworkCredential(accountName, accountPassword);
                smtpClient.EnableSsl = true;

                using MailMessage message = new();
                foreach (var filePath in filePaths)
                {
                    message.Attachments.Add(new Attachment(filePath.Key, MediaTypeNames.Application.Octet) { Name = filePath.Value });
                }

                message.From = new(accountName, email.FromDisplayName);

                foreach (var toAddress in email.ToAddresses)
                {
                    message.To.Add(new MailAddress(toAddress));
                }

                message.Subject = email.Subject;
                message.Body = email.Body;
                message.IsBodyHtml = email.IsBodyHtml;
                await smtpClient.SendMailAsync(message);
            }
            finally
            {
                if (tempDirectory != null)
                {
                    try
                    {
                        tempDirectory.Delete(recursive: true);
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            logger.LogWarning(ex, "邮件附件临时目录清理失败 {Directory}", tempDirectory.FullName);
                        }
                        catch (Exception)
                        {
                            // 清理告警不能覆盖本次邮件的发送结果
                        }
                    }
                }
            }

        }
    }

}
