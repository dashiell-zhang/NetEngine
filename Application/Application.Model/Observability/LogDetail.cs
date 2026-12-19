namespace Application.Model.Observability;

/// <summary>单条观测日志的完整内容、原始时间及结构化上下文</summary>
public sealed record LogDetail(long Id, DateTimeOffset? Timestamp, DateTimeOffset? ObservedTimestamp, DateTimeOffset ReceivedTime, string? Service, string? Instance, string? Environment, string? MachineName, int SeverityNumber, string SeverityText, string? BodyType, string? Body, string EventName, string? TraceId, string? SpanId, long Flags, string Attributes, string Resource, string Scope);