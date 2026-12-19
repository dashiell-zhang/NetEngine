namespace Application.Model.Observability;

/// <summary>时间段内的性能统计，耗时使用毫秒，百分比使用百分数，缺少有效采样时为空</summary>
public sealed record MetricBucket(DateTimeOffset StartTime, DateTimeOffset EndTime, double? Requests, double? Qps, double? ErrorPercent, double? AverageMs, double? P95Ms, double? P99Ms, double? CpuCores, double? MemoryMiB, double? Collections, double? Threads, double? QueueLength, double? DatabaseCalls, double? DatabaseMs, double? ClientCalls, double? ClientMs, double? Executions, double? Failures, double? Retries, double? TaskMs);