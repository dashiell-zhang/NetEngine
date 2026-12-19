using Application.Interface.Observability;
using Application.Model.Observability;
using IdentifierGenerator;
using Microsoft.EntityFrameworkCore;
using Observability.Database.Persistence;
using Observability.Database.Query;

namespace Application.Service.Observability;

/// <summary>从观测读库查询日志，不依赖链路是否存在</summary>
public sealed class LogQueryService(ReadObservabilityDatabaseContext database) : ILogQueryService
{

    /// <summary>按有效日志时间提取来源候选和级别统计，按筛选条件分页读取日志摘要</summary>
    public async Task<LogSearchResponse> SearchAsync(LogSearchRequest request, CancellationToken cancellationToken)
    {

        var start = QueryTime.Ceiling(request.StartTime);
        var end = QueryTime.Ceiling(request.EndTime);
        var logs = TimedLog.From(database.TelemetryLog).Where(item =>
            (item.Log.Timestamp >= start && item.Log.Timestamp < end) ||
            (item.Log.Timestamp == null && item.Time >= start && item.Time < end));
        var services = await logs.Where(item => item.Log.ServiceName != null && item.Log.ServiceName != "")
            .Select(item => item.Log.ServiceName!).Distinct().OrderBy(name => name).ToArrayAsync(cancellationToken);
        var environments = await logs.Where(item => item.Log.Environment != null && item.Log.Environment != "")
            .Select(item => item.Log.Environment!).Distinct().OrderBy(name => name).ToArrayAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(request.Service))
            logs = logs.Where(item => item.Log.ServiceName == request.Service.Trim());
        if (!string.IsNullOrWhiteSpace(request.Environment))
            logs = logs.Where(item => item.Log.Environment == request.Environment.Trim());
        var machines = await logs.Select(item => item.Log.Resource).MachineNamesAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.MachineName))
            logs = logs.Where(item => ObservabilityDatabaseContext.MachineName(item.Log.Resource) == request.MachineName);
        if (!string.IsNullOrWhiteSpace(request.TraceId))
            logs = logs.Where(item => item.Log.TraceId == request.TraceId.ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(request.SpanId))
            logs = logs.Where(item => item.Log.SpanId == request.SpanId.ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim().ToLowerInvariant();
            logs = logs.Where(item => (item.Log.Body != null && item.Log.Body.ToLower().Contains(keyword)) || item.Log.EventName.ToLower().Contains(keyword));
        }

        var timed = logs.Select(item => new
        {
            item.Log,
            item.Time,
            Level = item.Log.SeverityNumber >= 1 && item.Log.SeverityNumber <= 24 ? (item.Log.SeverityNumber - 1) / 4 + 1 : 0
        });
        var counts = new int[7];
        var groups = await timed.GroupBy(item => item.Level)
            .Select(group => new { Level = group.Key, Count = group.Count() }).ToListAsync(cancellationToken);
        foreach (var group in groups)
            counts[group.Level] = group.Count;
        var total = request.Level is int level ? counts[level] : counts.Sum();
        if (total == 0)
            return new(new() { List = [] }, counts, services, environments, machines);

        if (request.Level.HasValue)
            timed = timed.Where(item => item.Level == request.Level.Value);
        var rows = await timed.OrderByDescending(item => item.Time).ThenByDescending(item => item.Log.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)
            .Select(item => new LogSummary(item.Log.Id, item.Time, item.Log.ServiceName, item.Log.Environment, item.Log.SeverityNumber,
                item.Log.SeverityText.Length > 64 ? item.Log.SeverityText.Substring(0, 64) + "..." : item.Log.SeverityText,
                item.Log.Body != null && item.Log.Body.Length > 512 ? item.Log.Body.Substring(0, 512) + "..." : item.Log.Body,
                item.Log.EventName.Length > 256 ? item.Log.EventName.Substring(0, 256) + "..." : item.Log.EventName, item.Log.TraceId, item.Log.SpanId))
            .ToListAsync(cancellationToken);
        return new(new() { Total = total, List = rows }, counts, services, environments, machines);

    }


    /// <summary>只在展开详情时加载完整正文、属性、资源和采集范围</summary>
    public Task<LogDetail?> GetLogAsync(long id, CancellationToken cancellationToken) =>
        database.TelemetryLog.Where(log => log.Id == id)
            .Select(log => new LogDetail(log.Id, log.Timestamp, log.ObservedTimestamp, SnowflakeIdLayout.GetTimeById(log.Id),
                log.ServiceName, log.ServiceInstanceId, log.Environment, ObservabilityDatabaseContext.MachineName(log.Resource), log.SeverityNumber, log.SeverityText, log.BodyType, log.Body,
                log.EventName, log.TraceId, log.SpanId, log.Flags, log.Attributes, log.Resource, log.Scope))
            .FirstOrDefaultAsync(cancellationToken);

}