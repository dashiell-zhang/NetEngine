using Repository.Core.Bases;

namespace QueueTask.Database.Models;

/// <summary>
/// 保存任务入队时的 W3C 追踪上下文，主键复用对应的任务编号
/// </summary>
public sealed class QueueTaskTrace : CD
{

    /// <summary>
    /// 入队操作的链路标识、节点标识与采样标志
    /// </summary>
    public string TraceParent { get; set; } = "";


    /// <summary>
    /// 可选的追踪状态
    /// </summary>
    public string? TraceState { get; set; }

}
