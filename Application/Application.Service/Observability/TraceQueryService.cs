using Application.Interface.Observability;
using Application.Model.Observability;
using Microsoft.EntityFrameworkCore;
using Observability.Database.Persistence;
using Observability.Database.Query;

namespace Application.Service.Observability;

/// <summary>通过独立观测读库查询链路、节点和关联日志</summary>
public sealed class TraceQueryService(ReadObservabilityDatabaseContext database) : ITraceQueryService
{

    private const int SpanLimit = 2000;
    private const int LogLimit = 200;


    /// <summary>按节点筛选并汇总完整链路，仅为当前页的链路查找入口节点</summary>
    public async Task<TraceSearchResponse> SearchAsync(TraceSearchRequest request, CancellationToken cancellationToken)
    {

        var start = QueryTime.Ceiling(request.StartTime);
        var end = QueryTime.Ceiling(request.EndTime);
        var spans = database.LatestSpans();
        var matches = spans.Where(span => span.StartTime >= start && span.StartTime < end);
        var services = await matches.Where(span => span.ServiceName != null && span.ServiceName != "")
            .Select(span => span.ServiceName!).Distinct().OrderBy(name => name).ToArrayAsync(cancellationToken);
        var environments = await matches.Where(span => span.Environment != null && span.Environment != "")
            .Select(span => span.Environment!).Distinct().OrderBy(name => name).ToArrayAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.Service))
            matches = matches.Where(span => span.ServiceName == request.Service.Trim());
        if (!string.IsNullOrWhiteSpace(request.Environment))
            matches = matches.Where(span => span.Environment == request.Environment.Trim());
        var machines = await matches.Select(span => span.Resource).MachineNamesAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.MachineName))
            matches = matches.Where(span => ObservabilityDatabaseContext.MachineName(span.Resource) == request.MachineName);
        if (!string.IsNullOrWhiteSpace(request.Operation))
            matches = matches.Where(span => span.Name.ToLower().Contains(request.Operation.Trim().ToLower()));

        var traceIds = matches.Select(span => span.TraceId);
        var summaries = spans.Where(span => traceIds.Contains(span.TraceId))
            .GroupBy(span => span.TraceId)
            .Select(group => new
            {
                TraceId = group.Key,
                StartTime = group.Min(span => span.StartTime),
                DurationMs = group.Max(span => (span.StartTime - start).TotalMilliseconds + span.Duration / 1000000d)
                    - group.Min(span => (span.StartTime - start).TotalMilliseconds),
                SpanCount = group.Count(),
                ServiceCount = group.Where(span => span.ServiceName != null).Select(span => span.ServiceName).Distinct().Count(),
                ErrorCount = group.Count(span => span.StatusCode == 2)
            });
        if (request.ErrorsOnly)
            summaries = summaries.Where(trace => trace.ErrorCount > 0);
        if (request.MinDurationMs > 0)
            summaries = summaries.Where(trace => trace.DurationMs >= request.MinDurationMs);

        var total = await summaries.CountAsync(cancellationToken);
        if (total == 0)
            return new(new() { List = [] }, services, environments, machines);

        var sorted = request.SlowestFirst ? summaries.OrderByDescending(trace => trace.DurationMs) : summaries.OrderByDescending(trace => trace.StartTime);
        var page = sorted.ThenBy(trace => trace.TraceId).Skip((request.Page - 1) * request.PageSize).Take(request.PageSize);
        var rows = await (from trace in page
                          let rootId = spans.Where(span => span.TraceId == trace.TraceId)
                              .OrderBy(span => span.ParentSpanId != null).ThenBy(span => span.StartTime).ThenBy(span => span.SpanId)
                              .Select(span => span.Id).First()
                          join root in database.TelemetrySpan on rootId equals root.Id
                          orderby request.SlowestFirst ? trace.DurationMs : 0 descending, request.SlowestFirst ? start : trace.StartTime descending, trace.TraceId
                          select new TraceSummary(trace.TraceId, root.Name.Length > 256 ? root.Name.Substring(0, 256) + "..." : root.Name, root.ServiceName, trace.StartTime,
                              root.ParentSpanId == null ? root.Duration / 1000000d : null, trace.DurationMs, trace.SpanCount, trace.ServiceCount, trace.ErrorCount))
            .ToListAsync(cancellationToken);
        return new(new() { Total = total, List = rows }, services, environments, machines);

    }


    /// <summary>按时间读取节点摘要，仅在授权时查询关联日志预览</summary>
    public async Task<TraceDetail?> GetTraceAsync(string traceId, bool includeLogs, CancellationToken cancellationToken)
    {

        traceId = traceId.ToLowerInvariant();
        var spans = await database.LatestSpans().Where(span => span.TraceId == traceId)
            .OrderBy(span => span.StartTime).ThenBy(span => span.SpanId).Take(SpanLimit + 1)
            .Select(span => new TraceSpan(span.SpanId, span.ParentSpanId, span.Name.Length > 256 ? span.Name.Substring(0, 256) + "..." : span.Name,
                span.ServiceName, span.Kind, span.StartTime, span.Duration, span.StatusCode))
            .ToListAsync(cancellationToken);
        if (spans.Count == 0)
            return null;
        var moreSpans = spans.Count > SpanLimit;
        if (moreSpans) spans.RemoveAt(SpanLimit);
        if (!includeLogs)
            return new(spans, [], moreSpans, false, false);

        var logs = await TimedLog.From(database.TelemetryLog.Where(log => log.TraceId == traceId))
            .OrderBy(item => item.Time).ThenBy(item => item.Log.Id).Take(LogLimit + 1)
            .Select(item => new TraceLog(item.Log.Id, item.Log.SpanId, item.Log.ServiceName, item.Time, item.Log.SeverityNumber,
                item.Log.SeverityText.Length > 64 ? item.Log.SeverityText.Substring(0, 64) + "..." : item.Log.SeverityText,
                item.Log.Body != null && item.Log.Body.Length > 2048 ? item.Log.Body.Substring(0, 2048) + "..." : item.Log.Body))
            .ToListAsync(cancellationToken);
        return new(spans, logs.Take(LogLimit).ToList(), moreSpans, logs.Count > LogLimit, true);

    }


    /// <summary>仅在查看单个节点时加载完整操作名称、属性与事件</summary>
    public Task<TraceSpanDetail?> GetSpanAsync(string traceId, string spanId, CancellationToken cancellationToken) =>
        database.TelemetrySpan.Where(span => span.TraceId == traceId.ToLowerInvariant() && span.SpanId == spanId.ToLowerInvariant())
            .OrderByDescending(span => span.Id)
            .Select(span => new TraceSpanDetail(span.Name, span.ServiceInstanceId, span.Environment, ObservabilityDatabaseContext.MachineName(span.Resource), span.StatusMessage, span.Attributes, span.Events, span.Resource, span.Scope, span.Links))
            .FirstOrDefaultAsync(cancellationToken);

}
