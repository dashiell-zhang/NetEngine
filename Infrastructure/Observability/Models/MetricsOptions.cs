namespace Observability.Models;

/// <summary>
/// 周期导出和各指标源开关
/// </summary>
public sealed class MetricsOptions : CollectionOptions
{

    /// <summary>
    /// 周期导出间隔毫秒数
    /// </summary>
    public int ExportIntervalMilliseconds { get; set; } = 60000;


    /// <summary>
    /// 采集入站 HTTP 请求指标
    /// </summary>
    public bool AspNetCore { get; set; } = true;


    /// <summary>
    /// 采集外部 HTTP 请求指标
    /// </summary>
    public bool HttpClient { get; set; } = true;


    /// <summary>
    /// 采集运行时指标
    /// </summary>
    public bool Runtime { get; set; } = true;


    /// <summary>
    /// 采集数据库连接池与操作指标
    /// </summary>
    public bool PostgreSql { get; set; } = true;


    /// <summary>
    /// 采集数据库日志指标
    /// </summary>
    public bool DatabaseLogger { get; set; } = true;


    /// <summary>
    /// 采集文件日志指标
    /// </summary>
    public bool LocalFileLogger { get; set; } = false;


    /// <summary>
    /// 采集队列任务执行指标
    /// </summary>
    public bool QueueTask { get; set; } = true;


    /// <summary>
    /// 采集定时任务执行指标
    /// </summary>
    public bool ScheduleTask { get; set; } = true;

}
