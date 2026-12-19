namespace Application.Model.Observability;

/// <summary>链路关联日志的有效时间及摘要，保留接收编号用于精确打开详情</summary>
public sealed record TraceLog(long Id, string? SpanId, string? Service, DateTimeOffset Timestamp, int SeverityNumber, string SeverityText, string? Body);