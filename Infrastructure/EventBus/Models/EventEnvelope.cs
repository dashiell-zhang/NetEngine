namespace EventBus.Models;

/// <summary>
/// 在不同存储后端之间共用的事件内容
/// </summary>
/// <param name="EventId">事件标识</param>
/// <param name="EventName">发布方和监听方约定的事件名称</param>
/// <param name="Payload">事件参数的 JSON 文本，无参数时为 null</param>
public record EventEnvelope(Guid EventId, string EventName, string? Payload)
{

    /// <summary>
    /// 发布节点的 W3C 标识，普通消息不分配追踪字段
    /// </summary>
    public virtual string? TraceParent => null;


    /// <summary>
    /// 发布方传入的扩展追踪状态
    /// </summary>
    public virtual string? TraceState => null;


    /// <summary>
    /// 按是否携带上下文创建事件，保持无参数通知的空载荷
    /// </summary>
    public static EventEnvelope Create(Guid eventId, string eventName, string? payload, string? traceParent, string? traceState)
    {

        return string.IsNullOrEmpty(traceParent)
            ? new EventEnvelope(eventId, eventName, payload)
            : new TracedEvent(eventId, eventName, payload, traceParent, traceState);

    }


    /// <summary>
    /// 仅在跨进程传播时保存额外状态
    /// </summary>
    private sealed record TracedEvent : EventEnvelope
    {

        /// <summary>
        /// 消息对应的生产节点
        /// </summary>
        public override string TraceParent { get; }


        /// <summary>
        /// 与生产节点一起传输的上下文状态
        /// </summary>
        public override string? TraceState { get; }


        /// <summary>
        /// 保存传输层元数据，不混入消息正文
        /// </summary>
        public TracedEvent(Guid eventId, string eventName, string? payload, string traceParent, string? traceState) : base(eventId, eventName, payload)
        {

            TraceParent = traceParent;
            TraceState = traceState;

        }

    }

}
