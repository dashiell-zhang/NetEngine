namespace Application.Model.Observability;

/// <summary>可选服务、环境和机器、全窗口汇总、分桶统计、分桶秒数、缺少累计基线的指标及读取时跳过的异常点数</summary>
public sealed record MetricQueryResponse(string[] Services, string[] Environments, string[] MachineNames, MetricBucket Summary, List<MetricBucket> Buckets, int IntervalSeconds, string[] IncompleteMetrics, int SkippedPoints)
{

	/// <summary>超出单次查询容量，仅返回筛选候选，不提供部分统计</summary>
	public bool LimitExceeded { get; init; }


	/// <summary>来源候选数量或跨窗口候选补读超限，不影响当前筛选范围的统计</summary>
	public bool SourcesTruncated { get; init; }

}