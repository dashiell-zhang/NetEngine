namespace Observability.Models;

/// <summary>
/// 链路或日志的有界批量导出参数
/// </summary>
public sealed class ExportBatchOptions
{

    /// <summary>
    /// 队列最多保留的记录数
    /// </summary>
    public int MaxQueueSize { get; set; } = 2048;


    /// <summary>
    /// 单批最多导出的记录数
    /// </summary>
    public int MaxExportBatchSize { get; set; } = 512;


    /// <summary>
    /// 批量导出等待毫秒数
    /// </summary>
    public int ScheduledDelayMilliseconds { get; set; } = 5000;


    /// <summary>
    /// 批量处理器导出超时毫秒数
    /// </summary>
    public int ExportTimeoutMilliseconds { get; set; } = 30000;

}
