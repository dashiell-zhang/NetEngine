namespace Observability.Models;

/// <summary>
/// 标准日志导出配置
/// </summary>
public sealed class LogOptions : CollectionOptions
{

    /// <summary>
    /// 是否附加日志作用域
    /// </summary>
    public bool IncludeScopes { get; set; }


    /// <summary>
    /// 是否保留允许导出的格式化消息
    /// </summary>
    public bool IncludeFormattedMessage { get; set; } = true;


    /// <summary>
    /// 是否解析结构化状态
    /// </summary>
    public bool ParseStateValues { get; set; } = true;


    /// <summary>
    /// 日志批量导出参数
    /// </summary>
    public ExportBatchOptions Batch { get; set; } = new();

}
