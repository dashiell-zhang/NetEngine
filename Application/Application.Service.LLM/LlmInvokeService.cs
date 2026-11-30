using Application.Interface.LLM;
using Application.Model.LLM.Invocation;
using Common;
using IdentifierGenerator;
using LLM;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Repository;
using Repository.Database;
using SourceGenerator.Runtime.Attributes;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Transactions;

namespace Application.Service.LLM;

/// <summary>
/// LLM 调用服务
/// </summary>
[RegisterService(typeof(ILlmInvokeService), Lifetime = ServiceLifetime.Scoped)]
public partial class LlmInvokeService(DatabaseContext db, IDbContextFactory<DatabaseContext> dbFactory, IdService idService, ILlmClientFactory llmClientFactory, ILlmModelConfigResolver configResolver, ILogger<LlmInvokeService> logger) : ILlmInvokeService
{

    /// <summary>
    /// 按 LLM 应用 Code 调用对话接口，返回完整响应
    /// </summary>
    /// <param name="actorUserId">可空行为发起人用户ID</param>
    /// <param name="code">LLM 应用编码</param>
    /// <param name="parameters">提示词参数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>完整对话响应</returns>
    public async Task<LlmChatResponseDto> ChatAsync(long? actorUserId, string code, Dictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {

        var app = await db.LlmApp.AsNoTracking().Where(t => t.Code == code && t.IsEnable && t.DeleteTime == null).FirstOrDefaultAsync(cancellationToken);
        if (app == null)
        {
            throw new InvalidOperationException($"LLM app not found or disabled: {code}");
        }

        if (string.IsNullOrWhiteSpace(app.PromptTemplate))
        {
            throw new InvalidOperationException($"LLM app prompt template is required: {code}");
        }

        ArgumentNullException.ThrowIfNull(parameters);
        LlmChatTemplate.Validate(app.SystemPromptTemplate, app.PromptTemplate, parameters);

        var systemPrompt = LlmChatTemplate.Render(app.SystemPromptTemplate, parameters);
        var userPrompt = LlmChatTemplate.Render(app.PromptTemplate, parameters);

        List<ChatMessage> messages = [];
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new ChatMessage(ChatRole.System, systemPrompt));
        }

        messages.Add(new ChatMessage(ChatRole.User, userPrompt));

        var extraBody = ParseExtraBodyJson(app.ExtraBodyJson, code);

        var config = await configResolver.GetConfigAsync(app.LlmModelId, cancellationToken)
            ?? throw new InvalidOperationException($"LLM model config not found or disabled for app: {code}");

        var request = new ChatRequest(
            config.ModelId,
            messages,
            ExtraBody: extraBody
        );

        var client = llmClientFactory.CreateClient(config);
        var response = await client.ChatAsync(request, cancellationToken);

        var assistantContent = response.Choices.FirstOrDefault()?.Message.Content ?? string.Empty;
        await TrySaveConversationAsync(actorUserId, app.Id, systemPrompt, userPrompt, assistantContent, cancellationToken);

        return new LlmChatResponseDto(response.Model,
            response.Choices.Select(choice => new LlmChatChoiceDto(choice.Index,
                new LlmChatMessageDto((LlmChatRole)choice.Message.Role, choice.Message.Content), choice.FinishReason)).ToArray(),
            MapUsage(response.Usage), response.Id);

    }


    /// <summary>
    /// 按 LLM 应用 Code 调用对话接口，返回首条文本内容
    /// </summary>
    /// <param name="actorUserId">可空行为发起人用户ID</param>
    /// <param name="code">LLM 应用编码</param>
    /// <param name="parameters">提示词参数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>首条文本内容</returns>
    public async Task<string?> ChatContentAsync(long? actorUserId, string code, Dictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {

        var response = await ChatAsync(actorUserId, code, parameters, cancellationToken);
        return response.Choices.FirstOrDefault()?.Message.Content;
    }


    /// <summary>
    /// 按 LLM 应用 Code 调用流式对话接口
    /// </summary>
    /// <param name="actorUserId">可空行为发起人用户ID</param>
    /// <param name="code">LLM 应用编码</param>
    /// <param name="parameters">提示词参数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>流式对话响应</returns>
    public async IAsyncEnumerable<LlmChatStreamChunkDto> ChatStreamAsync(long? actorUserId, string code, Dictionary<string, string> parameters, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {

        var app = await db.LlmApp.AsNoTracking().Where(t => t.Code == code && t.IsEnable && t.DeleteTime == null).FirstOrDefaultAsync(cancellationToken);
        if (app == null)
        {
            throw new InvalidOperationException($"LLM app not found or disabled: {code}");
        }

        if (string.IsNullOrWhiteSpace(app.PromptTemplate))
        {
            throw new InvalidOperationException($"LLM app prompt template is required: {code}");
        }

        ArgumentNullException.ThrowIfNull(parameters);
        LlmChatTemplate.Validate(app.SystemPromptTemplate, app.PromptTemplate, parameters);

        var systemPrompt = LlmChatTemplate.Render(app.SystemPromptTemplate, parameters);
        var userPrompt = LlmChatTemplate.Render(app.PromptTemplate, parameters);

        List<ChatMessage> messages = [];
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new ChatMessage(ChatRole.System, systemPrompt));
        }

        messages.Add(new ChatMessage(ChatRole.User, userPrompt));

        var extraBody = ParseExtraBodyJson(app.ExtraBodyJson, code);

        var config = await configResolver.GetConfigAsync(app.LlmModelId, cancellationToken)
            ?? throw new InvalidOperationException($"LLM model config not found or disabled for app: {code}");

        var request = new ChatRequest(
            config.ModelId,
            messages,
            ExtraBody: extraBody
        );

        var client = llmClientFactory.CreateClient(config);
        var assistantBuilder = new StringBuilder(2048);
        var firstChoiceCompleted = false;
        await foreach (var chunk in client.ChatStreamAsync(request, cancellationToken).WithCancellation(cancellationToken))
        {
            foreach (var choice in chunk.Choices)
            {
                if (choice.Index != 0)
                    continue;

                assistantBuilder.Append(choice.Delta.Content);
                if (!string.IsNullOrWhiteSpace(choice.FinishReason))
                    firstChoiceCompleted = true;
            }

            yield return new LlmChatStreamChunkDto(chunk.Model,
                chunk.Choices.Select(choice => new LlmChatStreamChoiceDto(choice.Index,
                    new LlmChatStreamDeltaDto((LlmChatRole?)choice.Delta.Role, choice.Delta.Content), choice.FinishReason)).ToArray(),
                MapUsage(chunk.Usage), chunk.Id);
        }

        if (firstChoiceCompleted)
        {
            await TrySaveConversationAsync(actorUserId, app.Id, systemPrompt, userPrompt, assistantBuilder.ToString(), cancellationToken);
        }

    }


    /// <summary>
    /// 将基础设施用量转换为应用层结果契约
    /// </summary>
    private static LlmTokenUsageDto? MapUsage(Usage? usage)
    {

        return usage is null ? null : new LlmTokenUsageDto(usage.PromptTokens, usage.CompletionTokens, usage.TotalTokens);

    }


    /// <summary>
    /// 解析额外请求体 JSON
    /// </summary>
    private static Dictionary<string, JsonNode>? ParseExtraBodyJson(string? extraBodyJson, string code)
    {

        try
        {
            return LlmExtraBody.Parse(extraBodyJson);
        }
        catch (CustomException ex)
        {
            throw new InvalidOperationException($"LLM 应用 {code}：{ex.Message}", ex);
        }

    }


    /// <summary>
    /// 使用独立上下文和事务保存成功的会话记录
    /// </summary>
    /// <param name="actorUserId">可空行为发起人用户ID</param>
    /// <param name="llmAppId">LLM 应用ID</param>
    /// <param name="systemPrompt">系统提示词</param>
    /// <param name="userPrompt">用户提示词</param>
    /// <param name="assistantContent">助手回复内容</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns></returns>
    private async Task TrySaveConversationAsync(long? actorUserId, long llmAppId, string systemPrompt, string userPrompt, string assistantContent, CancellationToken cancellationToken)
    {

        try
        {
            using var suppressed = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);
            await using var logDb = await dbFactory.CreateDbContextAsync(cancellationToken);
            logDb.LlmConversation.Add(new LlmConversation
            {
                Id = idService.GetId(),
                LlmAppId = llmAppId,
                SystemContent = systemPrompt ?? string.Empty,
                UserContent = userPrompt ?? string.Empty,
                AssistantContent = assistantContent ?? string.Empty,
                CreateUserId = actorUserId
            });

            await logDb.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            try
            {
                logger.LogError(ex, "保存 LLM 对话记录失败 LlmAppId={LlmAppId}", llmAppId);
            }
            catch (Exception)
            {
                // 写错误日志失败时仍返回已取得的模型结果
            }
        }

    }

}
