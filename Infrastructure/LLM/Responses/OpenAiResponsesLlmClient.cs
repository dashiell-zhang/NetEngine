using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LLM.Responses;

/// <summary>
/// OpenAI Responses API 协议的通用 LLM 客户端
/// </summary>
public sealed class OpenAiResponsesLlmClient(HttpClient httpClient, LlmModelConfig settings) : ILlmClient
{

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };


    /// <summary>
    /// 以非流式方式发起 Responses API 请求
    /// </summary>
    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {

        ValidateSettings();
        ValidateRequest(request);

        var payload = BuildPayload(request, stream: false);
        if (payload["background"]?.GetValueKind() == JsonValueKind.True)
        {
            throw new InvalidOperationException("Non-streaming Responses calls require background to be false or omitted.");
        }

        using var response = await httpClient.PostAsync(
            settings.Endpoint,
            new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json"),
            cancellationToken);
        response.EnsureSuccessStatusCode();

        var dto = await response.Content.ReadFromJsonAsync<ResponseDto>(JsonOptions, cancellationToken);
        if (dto == null)
        {
            throw new InvalidOperationException("OpenAI Responses response is empty.");
        }

        if (dto.Status == "failed")
        {
            throw FailedResponseException(dto.Error?.Message, dto.Error?.Code);
        }

        if (dto.Status == "incomplete")
        {
            throw IncompleteResponseException(dto.IncompleteDetails?.Reason);
        }

        if (dto.Status is "queued" or "in_progress")
        {
            throw new InvalidOperationException($"OpenAI Responses has not finished (status: {dto.Status}).");
        }

        return Map(dto, request.Model);
    }


    /// <summary>
    /// 以流式方式发起 Responses API 请求
    /// </summary>
    public async IAsyncEnumerable<ChatStreamChunk> ChatStreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {

        ValidateSettings();
        ValidateRequest(request);

        var payload = BuildPayload(request, stream: true);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, settings.Endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };

        using var response = await httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var responseModel = request.Model;
        string? responseId = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line == null)
            {
                throw new EndOfStreamException("OpenAI Responses stream ended before response.completed or [DONE].");
            }

            if (line.Length == 0 || !line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var data = line["data:".Length..].Trim();
            if (data.Length == 0)
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }

            ResponseStreamEventDto? dto;
            try
            {
                dto = JsonSerializer.Deserialize<ResponseStreamEventDto>(data, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException("OpenAI Responses stream returned invalid JSON.", ex);
            }

            if (dto == null)
            {
                throw new InvalidOperationException("OpenAI Responses stream returned an empty JSON payload.");
            }

            if (dto.Type == "response.created")
            {
                responseModel = dto.Response?.Model ?? responseModel;
                responseId = dto.Response?.Id ?? responseId;
                continue;
            }

            var chunk = MapStreamEvent(dto, responseModel, responseId);
            if (chunk != null)
            {
                yield return chunk;
            }

            if (dto.Type == "response.completed")
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield break;
            }
        }

    }


    /// <summary>
    /// 校验模型配置
    /// </summary>
    private void ValidateSettings()
    {

        if (string.IsNullOrWhiteSpace(settings.Endpoint))
        {
            throw new InvalidOperationException("OpenAI Responses Endpoint is required.");
        }

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            throw new InvalidOperationException("OpenAI Responses ApiKey is required.");
        }
    }


    /// <summary>
    /// 校验调用请求
    /// </summary>
    private static void ValidateRequest(ChatRequest request)
    {

        if (string.IsNullOrWhiteSpace(request.Model))
        {
            throw new InvalidOperationException("LLM model is required (request.Model).");
        }

        if (request.Messages.Count == 0)
        {
            throw new InvalidOperationException("LLM messages are required (request.Messages).");
        }
    }


    /// <summary>
    /// 构造 Responses API 请求体
    /// </summary>
    private static JsonObject BuildPayload(ChatRequest request, bool stream)
    {

        var payload = new JsonObject
        {
            ["model"] = request.Model,
            ["input"] = new JsonArray(
                request.Messages.Select(m =>
                {
                    var message = new JsonObject
                    {
                        ["role"] = RoleToString(m.Role),
                        ["content"] = m.Content
                    };

                    return message;
                }).ToArray()),
            ["stream"] = stream
        };

        if (!string.IsNullOrWhiteSpace(request.User))
        {
            payload["user"] = request.User;
        }

        if (request.ExtraBody != null && request.ExtraBody.Count != 0)
        {
            foreach (var kv in request.ExtraBody)
            {
                if (string.IsNullOrWhiteSpace(kv.Key))
                {
                    continue;
                }

                if (payload.ContainsKey(kv.Key))
                {
                    throw new InvalidOperationException($"ExtraBody conflicts with base payload field: {kv.Key}");
                }

                payload[kv.Key] = kv.Value?.DeepClone();
            }
        }

        return payload;
    }


    /// <summary>
    /// 将 Responses 非流式响应映射为统一响应模型
    /// </summary>
    private static ChatResponse Map(ResponseDto dto, string fallbackModel)
    {

        var content = ExtractOutputText(dto);
        var choices = new List<ChatChoice>
        {
            new(0, new ChatMessage(ChatRole.Assistant, content), dto.Status)
        };

        var usage = dto.Usage == null
            ? null
            : new Usage(dto.Usage.InputTokens, dto.Usage.OutputTokens, dto.Usage.TotalTokens);

        return new ChatResponse(
            dto.Model ?? fallbackModel,
            choices,
            usage,
            dto.Id
        );
    }


    /// <summary>
    /// 使用当前响应的模型名和标识将流式事件映射为统一分片
    /// </summary>
    private static ChatStreamChunk? MapStreamEvent(ResponseStreamEventDto dto, string responseModel, string? responseId)
    {

        if (dto.Type is "response.output_text.delta" or "response.refusal.delta")
        {
            return new ChatStreamChunk(
                responseModel,
                [new ChatStreamChoiceDelta(0, new ChatStreamDelta(ChatRole.Assistant, dto.Delta), null)],
                null,
                dto.ResponseId ?? responseId);
        }

        if (string.Equals(dto.Type, "response.completed", StringComparison.Ordinal))
        {
            if (dto.Response == null)
            {
                throw new InvalidOperationException("OpenAI Responses completed event is missing the response payload.");
            }

            var usage = dto.Response.Usage == null
                ? null
                : new Usage(dto.Response.Usage.InputTokens, dto.Response.Usage.OutputTokens, dto.Response.Usage.TotalTokens);

            return new ChatStreamChunk(
                dto.Response.Model ?? responseModel,
                [new ChatStreamChoiceDelta(0, new ChatStreamDelta(null, null), dto.Response.Status)],
                usage,
                dto.Response.Id ?? responseId);
        }

        if (string.Equals(dto.Type, "response.failed", StringComparison.Ordinal))
        {
            var message = dto.Response?.Error?.Message ?? dto.Error?.Message ?? dto.Message;
            var code = dto.Response?.Error?.Code ?? dto.Error?.Code ?? dto.Code;
            throw FailedResponseException(message, code);
        }

        if (string.Equals(dto.Type, "response.incomplete", StringComparison.Ordinal))
        {
            throw IncompleteResponseException(dto.Response?.IncompleteDetails?.Reason);
        }

        if (string.Equals(dto.Type, "error", StringComparison.Ordinal))
        {
            var message = dto.Message ?? dto.Error?.Message ?? "OpenAI Responses stream returned an error.";
            var code = dto.Error?.Code ?? dto.Code;
            if (!string.IsNullOrWhiteSpace(code))
            {
                message += $" ({code})";
            }

            throw new InvalidOperationException(message);
        }

        return null;

    }


    /// <summary>
    /// 为失败的响应创建异常并保留平台错误消息和错误码
    /// </summary>
    private static InvalidOperationException FailedResponseException(string? message, string? code)
    {

        if (string.IsNullOrWhiteSpace(message))
            message = "OpenAI Responses response failed.";

        return new InvalidOperationException(string.IsNullOrWhiteSpace(code) ? message : $"{message} ({code})");

    }


    /// <summary>
    /// 为未完成的响应创建异常并保留平台提供的原因
    /// </summary>
    private static InvalidOperationException IncompleteResponseException(string? reason)
        => new(string.IsNullOrWhiteSpace(reason) ? "OpenAI Responses response is incomplete." : $"OpenAI Responses response is incomplete: {reason}");


    /// <summary>
    /// 按响应顺序提取回复文本和拒绝说明
    /// </summary>
    private static string ExtractOutputText(ResponseDto dto)
    {

        StringBuilder builder = new();
        var hasRefusal = false;
        foreach (var item in dto.Output ?? [])
        {
            if (item.Content == null)
            {
                continue;
            }

            foreach (var content in item.Content)
            {
                if (content.Type == "output_text")
                {
                    builder.Append(content.Text);
                }
                else if (content.Type == "refusal" && !string.IsNullOrEmpty(content.Refusal))
                {
                    builder.Append(content.Refusal);
                    hasRefusal = true;
                }
            }
        }

        // 顶层汇总文本可能省略拒绝说明，混合回复使用内容项还原原文
        return !hasRefusal && !string.IsNullOrEmpty(dto.OutputText) ? dto.OutputText : builder.ToString();
    }


    /// <summary>
    /// 将内部角色转换为 Responses API 角色
    /// </summary>
    private static string RoleToString(ChatRole role) => role switch
    {
        ChatRole.System => "system",
        ChatRole.User => "user",
        ChatRole.Assistant => "assistant",
        ChatRole.Tool => "assistant",
        _ => "user"
    };


    /// <summary>
    /// Responses API 非流式响应数据结构
    /// </summary>
    private sealed class ResponseDto
    {
        /// <summary>
        /// 响应标识
        /// </summary>
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        /// <summary>
        /// 实际使用的模型名称
        /// </summary>
        [JsonPropertyName("model")]
        public string? Model { get; set; }

        /// <summary>
        /// 响应状态
        /// </summary>
        [JsonPropertyName("status")]
        public string? Status { get; set; }

        /// <summary>
        /// SDK 友好的输出文本字段
        /// </summary>
        [JsonPropertyName("output_text")]
        public string? OutputText { get; set; }

        /// <summary>
        /// 输出项集合
        /// </summary>
        [JsonPropertyName("output")]
        public List<ResponseOutputItemDto>? Output { get; set; }

        /// <summary>
        /// 用量统计
        /// </summary>
        [JsonPropertyName("usage")]
        public ResponseUsageDto? Usage { get; set; }

        /// <summary>
        /// 错误详情
        /// </summary>
        [JsonPropertyName("error")]
        public ResponseErrorDto? Error { get; set; }


        /// <summary>
        /// 响应不完整详情
        /// </summary>
        [JsonPropertyName("incomplete_details")]
        public ResponseIncompleteDetailsDto? IncompleteDetails { get; set; }
    }


    /// <summary>
    /// Responses API 输出项数据结构
    /// </summary>
    private sealed class ResponseOutputItemDto
    {
        /// <summary>
        /// 输出项类型
        /// </summary>
        [JsonPropertyName("type")]
        public string? Type { get; set; }


        /// <summary>
        /// 输出角色
        /// </summary>
        [JsonPropertyName("role")]
        public string? Role { get; set; }

        /// <summary>
        /// 输出内容集合
        /// </summary>
        [JsonPropertyName("content")]
        public List<ResponseOutputContentDto>? Content { get; set; }
    }


    /// <summary>
    /// Responses API 输出内容数据结构
    /// </summary>
    private sealed class ResponseOutputContentDto
    {
        /// <summary>
        /// 输出内容类型
        /// </summary>
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        /// <summary>
        /// 输出文本
        /// </summary>
        [JsonPropertyName("text")]
        public string? Text { get; set; }


        /// <summary>
        /// 模型返回的拒绝说明
        /// </summary>
        [JsonPropertyName("refusal")]
        public string? Refusal { get; set; }
    }


    /// <summary>
    /// Responses API 流式事件数据结构
    /// </summary>
    private sealed class ResponseStreamEventDto
    {
        /// <summary>
        /// 事件类型
        /// </summary>
        [JsonPropertyName("type")]
        public string? Type { get; set; }


        /// <summary>
        /// 错误代码
        /// </summary>
        [JsonPropertyName("code")]
        public string? Code { get; set; }

        /// <summary>
        /// 响应标识
        /// </summary>
        [JsonPropertyName("response_id")]
        public string? ResponseId { get; set; }

        /// <summary>
        /// 文本增量
        /// </summary>
        [JsonPropertyName("delta")]
        public string? Delta { get; set; }

        /// <summary>
        /// 完整响应
        /// </summary>
        [JsonPropertyName("response")]
        public ResponseDto? Response { get; set; }

        /// <summary>
        /// 错误消息
        /// </summary>
        [JsonPropertyName("message")]
        public string? Message { get; set; }

        /// <summary>
        /// 错误详情
        /// </summary>
        [JsonPropertyName("error")]
        public ResponseErrorDto? Error { get; set; }
    }


    /// <summary>
    /// Responses API 错误详情数据结构
    /// </summary>
    private sealed class ResponseErrorDto
    {
        /// <summary>
        /// 错误代码
        /// </summary>
        [JsonPropertyName("code")]
        public string? Code { get; set; }


        /// <summary>
        /// 错误消息
        /// </summary>
        [JsonPropertyName("message")]
        public string? Message { get; set; }
    }


    /// <summary>
    /// Responses API 响应不完整详情数据结构
    /// </summary>
    private sealed class ResponseIncompleteDetailsDto
    {

        /// <summary>
        /// 响应不完整原因
        /// </summary>
        [JsonPropertyName("reason")]
        public string? Reason { get; set; }

    }


    /// <summary>
    /// Responses API 用量统计数据结构
    /// </summary>
    private sealed class ResponseUsageDto
    {
        /// <summary>
        /// 输入 token 数
        /// </summary>
        [JsonPropertyName("input_tokens")]
        public int? InputTokens { get; set; }

        /// <summary>
        /// 输出 token 数
        /// </summary>
        [JsonPropertyName("output_tokens")]
        public int? OutputTokens { get; set; }

        /// <summary>
        /// 总 token 数
        /// </summary>
        [JsonPropertyName("total_tokens")]
        public int? TotalTokens { get; set; }
    }

}
