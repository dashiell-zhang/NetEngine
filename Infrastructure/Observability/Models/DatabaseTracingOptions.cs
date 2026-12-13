namespace Observability.Models;

/// <summary>
/// 数据库追踪内容配置
/// </summary>
public sealed class DatabaseTracingOptions : CollectionOptions
{

    /// <summary>
    /// 是否采集没有父节点的数据库操作，包括后台轮询
    /// </summary>
    public bool IncludeRootSpans { get; set; }


    /// <summary>
    /// 是否允许导出 SQL 文本，默认禁止
    /// </summary>
    public bool IncludeSqlText { get; set; }

}
