namespace Application.Model.Observability;

/// <summary>观测日志列表项，正文仅作预览</summary>
public sealed record LogSummary(long Id, DateTimeOffset Time, string? Service, string? Environment, int SeverityNumber, string SeverityText, string? Body, string EventName, string? TraceId, string? SpanId);