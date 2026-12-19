namespace Application.Model.Observability;

/// <summary>瀑布图节点及原始 OTLP 类型、状态与纳秒耗时</summary>
public sealed record TraceSpan(string SpanId, string? ParentSpanId, string Name, string? Service, int Kind, DateTimeOffset StartTime, long Duration, int StatusCode);