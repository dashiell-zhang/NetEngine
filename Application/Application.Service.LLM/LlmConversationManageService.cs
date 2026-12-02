using Application.Interface.LLM;
using Application.Model.LLM.LlmConversation;
using Application.Model.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Repository;
using SourceGenerator.Runtime.Attributes;

namespace Application.Service.LLM;

/// <summary>
/// LLM 对话记录管理服务
/// </summary>
[RegisterService(typeof(ILlmConversationManageService), Lifetime = ServiceLifetime.Scoped)]
public class LlmConversationManageService(ReadDatabaseContext readDb) : ILlmConversationManageService
{

    /// <summary>
    /// 分页查询会话记录，包含已删除应用的历史调用
    /// </summary>
    public async Task<PageListDto<LlmConversationDto>> GetLlmConversationListAsync(LlmConversationPageRequestDto request, CancellationToken cancellationToken = default)
    {

        PageListDto<LlmConversationDto> result = new();

        // 历史记录需要读取已软删除应用的名称和 Code，会话自身仍按软删除状态过滤
        var query = readDb.LlmConversation.IgnoreQueryFilters().Where(t => t.DeleteTime == null);

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();

            query = query.Where(t =>
                t.LlmApp.Code.Contains(keyword) || t.LlmApp.Name.Contains(keyword) ||
                (t.SystemContent != null && t.SystemContent.Contains(keyword)) ||
                (t.UserContent != null && t.UserContent.Contains(keyword)) ||
                (t.AssistantContent != null && t.AssistantContent.Contains(keyword)));
        }

        if (request.StartTime.HasValue)
        {
            // PostgreSQL 时间戳参数统一使用 UTC，保留输入偏移表示的同一时刻
            var startTime = request.StartTime.Value.ToUniversalTime();
            query = query.Where(t => t.CreateTime >= startTime);
        }

        if (request.EndTime.HasValue)
        {
            var endTime = request.EndTime.Value.ToUniversalTime();
            query = query.Where(t => t.CreateTime <= endTime);
        }

        result.Total = await query.CountAsync(cancellationToken);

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
                .Select(t => new LlmConversationDto
                {
                    Id = t.Id,
                    LlmAppId = t.LlmAppId,
                    LlmAppCode = t.LlmApp.Code,
                    LlmAppName = t.LlmApp.Name,
                    CreateUserId = t.CreateUserId,
                    CreateUserName = t.CreateUser != null && t.CreateUser.DeleteTime == null ? t.CreateUser.Name : null,
                    CreateTime = t.CreateTime,
                    SystemContent = t.SystemContent,
                    UserContent = t.UserContent,
                    AssistantContent = t.AssistantContent
                })
                .Skip(skip)
                .Take(request.PageSize)
                .ToListAsync(cancellationToken);
        }

        return result;

    }
}
