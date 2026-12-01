using Application.Interface.LLM;
using Application.Model.LLM.LlmModel;
using Application.Model.Shared;
using Common;
using DistributedLock;
using IdentifierGenerator;
using LLM;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Repository;
using Repository.Database;
using SourceGenerator.Runtime.Attributes;

namespace Application.Service.LLM;

/// <summary>
/// LLM 模型配置服务
/// </summary>
[RegisterService(typeof(ILlmModelService), Lifetime = ServiceLifetime.Scoped)]
public class LlmModelService(DatabaseContext db, IdService idService, IDistributedLock distributedLock) : ILlmModelService
{

    /// <summary>
    /// 获取 LLM 模型配置列表
    /// </summary>
    public async Task<PageListDto<LlmModelDto>> GetLlmModelListAsync(LlmModelPageRequestDto request)
    {

        PageListDto<LlmModelDto> result = new();

        var query = db.LlmModel.Where(t => t.DeleteTime == null).AsQueryable();

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();
            query = query.Where(t =>
                t.Name.Contains(keyword) ||
                t.ModelId.Contains(keyword) ||
                (t.Remark != null && t.Remark.Contains(keyword)));
        }

        if (request.IsEnable != null)
        {
            query = query.Where(t => t.IsEnable == request.IsEnable.Value);
        }

        result.Total = await query.CountAsync();

        if (result.Total != 0)
        {
            var skip = request.Skip();
            if (skip >= result.Total)
            {
                result.List = [];
                return result;
            }

            result.List = await query
                .OrderByDescending(t => t.Id)
                .Select(t => new LlmModelDto
                {
                    Id = t.Id,
                    RowVersion = t.RowVersion,
                    Name = t.Name,
                    ModelId = t.ModelId,
                    Endpoint = t.Endpoint,
                    ProtocolType = t.ProtocolType,
                    IsEnable = t.IsEnable,
                    Remark = t.Remark,
                    CreateTime = t.CreateTime,
                    UpdateTime = t.UpdateTime
                })
                .Skip(skip)
                .Take(request.PageSize)
                .ToListAsync();
        }

        return result;
    }


    /// <summary>
    /// 创建 LLM 模型配置
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="createLlmModel">模型配置创建内容</param>
    /// <returns>模型配置ID</returns>
    public async Task<long> CreateLlmModelAsync(long actorUserId, EditLlmModelDto createLlmModel)
    {

        var name = createLlmModel.Name.Trim();
        var modelId = createLlmModel.ModelId.Trim();
        var endpoint = ValidateEndpoint(createLlmModel.Endpoint);

        ValidateProtocolType(createLlmModel.ProtocolType);

        if (string.IsNullOrWhiteSpace(createLlmModel.ApiKey))
        {
            throw new CustomException("接口密钥不可以空");
        }

        var apiKey = createLlmModel.ApiKey.Trim();

        await using var lockHandle = await distributedLock.TryLockAsync("llm:model:name:" + name);
        if (lockHandle == null)
        {
            throw new CustomException("当前模型名称正在处理中，请稍后重试");
        }

        var isHave = await db.LlmModel.Where(t => t.Name == name && t.DeleteTime == null).AnyAsync();
        if (isHave)
        {
            throw new CustomException("名称已存在");
        }

        LlmModel llmModel = new()
        {
            Id = idService.GetId(),
            Name = name,
            ModelId = modelId,
            Endpoint = endpoint,
            ApiKey = apiKey,
            ProtocolType = createLlmModel.ProtocolType,
            IsEnable = createLlmModel.IsEnable,
            Remark = createLlmModel.Remark,
            CreateUserId = actorUserId
        };

        db.LlmModel.Add(llmModel);
        await db.SaveChangesAsync();

        return llmModel.Id;
    }


    /// <summary>
    /// 更新 LLM 模型配置
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="id">模型配置ID</param>
    /// <param name="updateLlmModel">模型配置修改内容</param>
    /// <returns>是否更新成功</returns>
    public async Task<bool> UpdateLlmModelAsync(long actorUserId, long id, EditLlmModelDto updateLlmModel)
    {

        var name = updateLlmModel.Name.Trim();
        var modelId = updateLlmModel.ModelId.Trim();
        var endpoint = ValidateEndpoint(updateLlmModel.Endpoint);

        ValidateProtocolType(updateLlmModel.ProtocolType);

        await using var lockHandle = await distributedLock.TryLockAsync("llm:model:name:" + name);
        if (lockHandle == null)
        {
            throw new CustomException("当前模型名称正在处理中，请稍后重试");
        }

        await using var modelLockHandle = await distributedLock.TryLockAsync("llm:model:id:" + id);
        if (modelLockHandle == null)
        {
            throw new CustomException("当前模型正在处理中，请稍后重试");
        }

        var llmModel = await db.LlmModel.Where(t => t.Id == id && t.DeleteTime == null).FirstOrDefaultAsync();

        if (llmModel == null)
        {
            throw new CustomException("无效的 id");
        }

        llmModel.EnsureRowVersion(updateLlmModel.RowVersion);

        var isHave = await db.LlmModel.Where(t => t.Id != id && t.Name == name && t.DeleteTime == null).AnyAsync();
        if (isHave)
        {
            throw new CustomException("名称已存在");
        }

        if (llmModel.IsEnable && !updateLlmModel.IsEnable)
        {
            var hasEnabledLlmApp = await db.LlmApp.Where(t => t.LlmModelId == id && t.IsEnable && t.DeleteTime == null).AnyAsync();
            if (hasEnabledLlmApp)
            {
                throw new CustomException("当前模型下存在已启用的 LLM 应用，无法禁用");
            }
        }

        if (llmModel.ProtocolType != updateLlmModel.ProtocolType && (llmModel.ProtocolType == (int)LlmProtocolType.SystemOne || updateLlmModel.ProtocolType == (int)LlmProtocolType.SystemOne) && await db.LlmApp.AnyAsync(app => app.LlmModelId == id))
        {
            throw new CustomException("该模型仍被应用引用，请先调整关联应用再切换决策协议");
        }

        llmModel.Name = name;
        llmModel.ModelId = modelId;
        llmModel.Endpoint = endpoint;

        if (!string.IsNullOrWhiteSpace(updateLlmModel.ApiKey))
        {
            llmModel.ApiKey = updateLlmModel.ApiKey.Trim();
        }
        llmModel.ProtocolType = updateLlmModel.ProtocolType;
        llmModel.IsEnable = updateLlmModel.IsEnable;
        llmModel.Remark = updateLlmModel.Remark;
        llmModel.UpdateUserId = actorUserId;

        await db.SaveChangesAsync();

        return true;
    }


    /// <summary>
    /// 删除 LLM 模型配置
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="id">模型配置ID</param>
    /// <returns>是否删除成功</returns>
    public async Task<bool> DeleteLlmModelAsync(long actorUserId, long id)
    {

        await using var modelLockHandle = await distributedLock.TryLockAsync("llm:model:id:" + id);
        if (modelLockHandle == null)
        {
            throw new CustomException("当前模型正在处理中，请稍后重试");
        }

        var llmModel = await db.LlmModel.Where(t => t.Id == id && t.DeleteTime == null).FirstOrDefaultAsync();

        if (llmModel != null)
        {
            var hasLlmApp = await db.LlmApp.Where(t => t.LlmModelId == id && t.DeleteTime == null).AnyAsync();
            if (hasLlmApp)
            {
                throw new CustomException("当前模型下存在 LLM 应用，无法删除");
            }

            llmModel.DeleteTime = DateTimeOffset.UtcNow;
            llmModel.DeleteUserId = actorUserId;
            await db.SaveChangesAsync();
        }

        return true;
    }


    /// <summary>
    /// 获取 LLM 模型下拉列表（仅启用的模型）
    /// </summary>
    public async Task<List<LlmModelSelectDto>> GetLlmModelSelectAsync()
    {
        return await db.LlmModel
            .AsNoTracking()
            .Where(t => t.IsEnable && t.DeleteTime == null)
            .OrderBy(t => t.Name)
            .Select(t => new LlmModelSelectDto
            {
                Id = t.Id,
                Name = t.Name,
                ModelId = t.ModelId,
                ProtocolType = t.ProtocolType
            })
            .ToListAsync();
    }


    /// <summary>
    /// 校验模型端点为带主机名的 HTTP 或 HTTPS 绝对地址并返回去除首尾空白的原文
    /// </summary>
    private static string ValidateEndpoint(string? endpoint)
    {

        var address = endpoint?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || !uri.IsWellFormedOriginalString())
        {
            throw new CustomException("请输入以 http:// 或 https:// 开头的完整端点地址");
        }

        return address;

    }


    /// <summary>
    /// 校验 LLM 协议类型
    /// </summary>
    private static void ValidateProtocolType(int protocolType)
    {

        if (!Enum.IsDefined(typeof(LlmProtocolType), protocolType))
        {
            throw new CustomException("无效的协议类型");
        }
    }

}
