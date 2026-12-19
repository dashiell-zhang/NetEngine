using Observability.Database.Persistence;

namespace Observability.Database.Query;

/// <summary>按接收编号保留同一链路内每个节点的最后一次上报</summary>
public static class TraceQueries
{

    /// <summary>在事件时间和业务筛选之前消除重试产生的重复节点</summary>
    public static IQueryable<TelemetrySpan> LatestSpans(this ReadObservabilityDatabaseContext database) =>
        database.TelemetrySpan.Where(span => !database.TelemetrySpan.Any(other => other.TraceId == span.TraceId && other.SpanId == span.SpanId && other.Id > span.Id));

}