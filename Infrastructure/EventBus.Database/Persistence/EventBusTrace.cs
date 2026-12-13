using Repository.Core.Bases;

namespace EventBus.Database.Persistence;

/// <summary>
/// 广播消息的跨进程传播信息，主键复用 EventBusMessage.Id
/// </summary>
public sealed class EventBusTrace : CD
{

    /// <summary>
    /// 标识发布活动及其采样标志的 W3C 上下文
    /// </summary>
    public string TraceParent { get; set; } = "";


    /// <summary>
    /// 发布方传递的可选追踪状态
    /// </summary>
    public string? TraceState { get; set; }

}
