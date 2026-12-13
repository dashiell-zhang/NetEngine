namespace Observability.Models;

/// <summary>
/// 自动采集与框架埋点配置
/// </summary>
public sealed class TracingOptions : CollectionOptions
{

    /// <summary>
    /// 根链路采样与父级决策
    /// </summary>
    public TraceSamplingOptions Sampling { get; set; } = new();


    /// <summary>
    /// 接收的 HTTP 请求
    /// </summary>
    public WebTracingOptions AspNetCore { get; set; } = new();


    /// <summary>
    /// 外部 HTTP 请求
    /// </summary>
    public CollectionOptions HttpClient { get; set; } = new();


    /// <summary>
    /// Npgsql 操作
    /// </summary>
    public DatabaseTracingOptions PostgreSql { get; set; } = new();


    /// <summary>
    /// 标注追踪特性的方法
    /// </summary>
    public CollectionOptions BusinessMethod { get; set; } = new();


    /// <summary>
    /// 队列任务
    /// </summary>
    public PropagationOptions QueueTask { get; set; } = new();


    /// <summary>
    /// 定时任务
    /// </summary>
    public CollectionOptions ScheduleTask { get; set; } = new();


    /// <summary>
    /// 事件广播
    /// </summary>
    public PropagationOptions EventBus { get; set; } = new();


    /// <summary>
    /// 链路批量导出参数
    /// </summary>
    public ExportBatchOptions Batch { get; set; } = new();

}
