namespace Observability.Models;

/// <summary>
/// 异步处理链路的传播策略
/// </summary>
public sealed class PropagationOptions : CollectionOptions
{

    /// <summary>
    /// 是否写入并恢复跨进程追踪上下文
    /// </summary>
    public bool PropagateContext { get; set; } = true;

}
