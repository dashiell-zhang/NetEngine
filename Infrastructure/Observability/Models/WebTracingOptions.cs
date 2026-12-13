namespace Observability.Models;

/// <summary>
/// 入站请求过滤配置
/// </summary>
public sealed class WebTracingOptions : CollectionOptions
{

    /// <summary>
    /// 按完整路径段排除的前缀
    /// </summary>
    public string[] ExcludedPaths { get; set; } = [];

}
