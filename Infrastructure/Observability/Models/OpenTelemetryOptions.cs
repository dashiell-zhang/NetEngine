namespace Observability.Models;

/// <summary>
/// 启动时绑定的 OpenTelemetry 配置，各宿主独立使用
/// </summary>
public sealed class OpenTelemetryOptions
{

    /// <summary>
    /// 是否启用观测能力
    /// </summary>
    public bool Enabled { get; set; }


    /// <summary>
    /// 启用任一观测信号时必填的服务名称
    /// </summary>
    public string ServiceName { get; set; } = "";


    /// <summary>
    /// 多个服务共用的命名空间，留空时不设置该资源属性
    /// </summary>
    public string? ServiceNamespace { get; set; }


    /// <summary>
    /// 发布版本，留空时使用入口程序集版本
    /// </summary>
    public string? ServiceVersion { get; set; }


    /// <summary>
    /// 三类信号共用的导出目标
    /// </summary>
    public OtlpOptions Otlp { get; set; } = new();


    /// <summary>
    /// 链路采集策略
    /// </summary>
    public TracingOptions Tracing { get; set; } = new();


    /// <summary>
    /// 指标订阅范围
    /// </summary>
    public MetricsOptions Metrics { get; set; } = new();


    /// <summary>
    /// 日志导出策略
    /// </summary>
    public LogOptions Logs { get; set; } = new();


    /// <summary>
    /// 启动注册阶段是否选择业务追踪代理
    /// </summary>
    public bool TraceMethods => Enabled && Tracing.Enabled && Tracing.BusinessMethod.Enabled;


    /// <summary>
    /// 是否追踪入队与执行
    /// </summary>
    public bool TraceQueue => Enabled && Tracing.Enabled && Tracing.QueueTask.Enabled;


    /// <summary>
    /// 是否追踪广播及监听
    /// </summary>
    public bool TraceEvents => Enabled && Tracing.Enabled && Tracing.EventBus.Enabled;

}
