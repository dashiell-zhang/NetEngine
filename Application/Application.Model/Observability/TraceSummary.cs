namespace Application.Model.Observability;

/// <summary>去重后的整条链路摘要，根节点缺失时使用首个节点作为显示名称，根耗时保留为空</summary>
public sealed record TraceSummary(string TraceId, string Name, string? Service, DateTimeOffset StartTime, double? RootDurationMs, double DurationMs, int SpanCount, int ServiceCount, int ErrorCount);