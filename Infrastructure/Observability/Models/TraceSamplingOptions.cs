namespace Observability.Models;

/// <summary>
/// 链路采样策略
/// </summary>
public sealed class TraceSamplingOptions
{

    /// <summary>
    /// 根据父节点决定采样或独立按比例采样
    /// </summary>
    public string Type { get; set; } = "ParentBasedTraceIdRatio";


    /// <summary>
    /// 根链路采样比例，范围为零至一
    /// </summary>
    public double Ratio { get; set; } = 1;

}
