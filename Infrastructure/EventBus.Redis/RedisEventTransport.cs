using EventBus.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using System.Globalization;

namespace EventBus.Redis;

/// <summary>
/// 以 Redis Streams 保存并广播事件
/// </summary>
public sealed class RedisEventTransport(IConnectionMultiplexer connection, IOptions<EventBusOptions> options, ILogger<RedisEventTransport> logger) : IEventTransport
{

    /// <summary>
    /// 当前广播范围使用的事件流键
    /// </summary>
    private readonly RedisKey streamKey = $"eventbus:{options.Value.Scope}";


    /// <summary>
    /// 关闭时保留原始流字段和读取路径
    /// </summary>
    private readonly bool propagateContext = options.Value.PropagateContext;


    /// <summary>
    /// 原子读取当前末尾，空流从零位置开始
    /// </summary>
    public async Task<string> GetPositionAsync(CancellationToken cancellationToken = default)
    {

        cancellationToken.ThrowIfCancellationRequested();
        var entries = await connection.GetDatabase().StreamRangeAsync(streamKey, count: 1, messageOrder: Order.Descending).WaitAsync(cancellationToken);
        return entries.Length == 0 ? "0-0" : entries[0].Id.ToString();

    }


    /// <summary>
    /// 等待 Redis 确认事件写入，不使用竞争消费组
    /// </summary>
    public async Task AppendAsync(EventEnvelope message, CancellationToken cancellationToken = default)
    {

        cancellationToken.ThrowIfCancellationRequested();
        var eventId = new NameValueEntry("event-id", message.EventId.ToString("N"));
        var eventName = new NameValueEntry("event-name", message.EventName);
        var traceParent = propagateContext ? message.TraceParent : null;
        var traceState = traceParent is null ? null : message.TraceState;
        var fields = new NameValueEntry[2 + (message.Payload is null ? 0 : 1) + (traceParent is null ? 0 : 1) + (traceState is null ? 0 : 1)];
        fields[0] = eventId;
        fields[1] = eventName;
        int index = 2;
        if (message.Payload is not null)
            fields[index++] = new NameValueEntry("payload", message.Payload);
        if (traceParent is not null)
            fields[index++] = new NameValueEntry("traceparent", traceParent);
        if (traceState is not null)
            fields[index] = new NameValueEntry("tracestate", traceState);
        await connection.GetDatabase().StreamAddAsync(streamKey, fields).WaitAsync(cancellationToken);

    }


    /// <summary>
    /// 从当前进程的原位置继续读取事件，保留无效记录的位置以便推进游标
    /// </summary>
    public async Task<IReadOnlyList<EventRecord>> ReadAsync(string position, int count, CancellationToken cancellationToken = default)
    {

        cancellationToken.ThrowIfCancellationRequested();
        var entries = await connection.GetDatabase().StreamReadAsync(streamKey, position, count).WaitAsync(cancellationToken);
        return entries.Select(ReadRecord).ToArray();

    }


    /// <summary>
    /// 逐条解析事件，格式错误时记录告警并返回仅用于推进位置的空消息
    /// </summary>
    private EventRecord ReadRecord(StreamEntry entry)
    {

        var id = entry.Id.ToString();
        try
        {
            string? parent = null;
            string? state = null;
            bool duplicateParent = false;
            bool duplicateState = false;
            string? eventName = null;
            string? eventId = null;
            string? payload = null;
            foreach (var field in entry.Values)
            {
                switch (field.Name.ToString())
                {
                    case "traceparent" when propagateContext:
                        duplicateParent |= parent is not null;
                        parent = field.Value.ToString();
                        break;
                    case "tracestate" when propagateContext:
                        duplicateState |= state is not null;
                        state = field.Value.ToString();
                        break;
                    case "event-id" when eventId is null:
                        eventId = field.Value.ToString();
                        break;
                    case "event-name" when eventName is null:
                        eventName = field.Value.ToString();
                        break;
                    case "payload" when payload is null:
                        payload = field.Value.ToString();
                        break;
                    case "event-id" or "event-name" or "payload":
                        throw new FormatException("广播事件字段重复");
                }
            }

            var publishedAt = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(id.AsSpan(0, id.IndexOf('-')), CultureInfo.InvariantCulture));
            if (string.IsNullOrWhiteSpace(eventName) || !Guid.TryParse(eventId, out var messageId))
            {
                throw new FormatException("广播事件名称或编号无效");
            }

            return new EventRecord(id, publishedAt, EventEnvelope.Create(messageId, eventName, payload, duplicateParent ? null : parent, duplicateState ? null : state));
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            logger.LogWarning(ex, "跳过格式无效的广播记录 StreamKey={StreamKey} Position={Position}", streamKey.ToString(), id);
            return new EventRecord(id, default, null);
        }

    }


    /// <summary>
    /// 按发布时间裁剪历史，保留流本身及其位置
    /// </summary>
    public async Task TrimAsync(DateTimeOffset before, CancellationToken cancellationToken = default)
    {

        cancellationToken.ThrowIfCancellationRequested();
        var minId = $"{Math.Max(0, before.ToUnixTimeMilliseconds()).ToString(CultureInfo.InvariantCulture)}-0";
        await connection.GetDatabase().StreamTrimByMinIdAsync(streamKey, minId, false).WaitAsync(cancellationToken);

    }

}
