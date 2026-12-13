namespace EventBus.Models;

/// <summary>
/// 配置广播范围、历史保留时间及读取与清理周期
/// </summary>
public sealed class EventBusOptions
{

    /// <summary>
    /// 是否追踪每次发布与监听器调用
    /// </summary>
    internal bool TracingEnabled { get; set; }


    /// <summary>
    /// 是否通过当前后端传播发布者上下文，由宿主在启动时决定
    /// </summary>
    public bool PropagateContext { get; internal set; }


    /// <summary>
    /// 当前宿主选择的事件存储后端
    /// </summary>
    public EventBusProvider Provider { get; set; } = EventBusProvider.Redis;


    /// <summary>
    /// 互通实例共用的项目和环境范围
    /// </summary>
    public string Scope { get; set; } = "NetEngine";


    /// <summary>
    /// 事件历史保留时间，派发前据此判断事件是否已到期
    /// </summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(1);


    /// <summary>
    /// 没有新事件或后端断线时的读取间隔
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);


    /// <summary>
    /// 清理过期事件的间隔
    /// </summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(1);


    /// <summary>
    /// 每次读取的事件条数
    /// </summary>
    public int BatchSize { get; set; } = 100;

}
