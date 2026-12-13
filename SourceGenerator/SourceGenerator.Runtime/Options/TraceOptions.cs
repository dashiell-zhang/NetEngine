namespace SourceGenerator.Runtime.Options;

/// <summary>
/// 保存生成器为当前业务方法确定的追踪配置
/// </summary>
public sealed class TraceOptions
{

    /// <summary>
    /// 跨调用复用的业务链路节点名称
    /// </summary>
    public string? Name { get; init; }

}
