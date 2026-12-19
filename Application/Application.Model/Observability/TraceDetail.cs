namespace Application.Model.Observability;

/// <summary>链路节点和已授权的关联日志，标明读取权限及是否超过展示上限</summary>
public sealed record TraceDetail(List<TraceSpan> Spans, List<TraceLog> Logs, bool MoreSpans, bool MoreLogs, bool CanReadLogs);