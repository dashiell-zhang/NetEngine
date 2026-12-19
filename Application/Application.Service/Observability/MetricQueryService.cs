using Application.Interface.Observability;
using Application.Model.Observability;
using Microsoft.EntityFrameworkCore;
using Observability.Database.Persistence;
using Observability.Database.Query;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Application.Service.Observability;

/// <summary>按 OTLP 采样时间读取固定指标，同一序列仅保留最新的接收记录</summary>
public sealed class MetricQueryService(ReadObservabilityDatabaseContext database) : IMetricQueryService
{

    private const int MaxPoints = 500_000;
    private const int MaxSeries = 10_000;
    private const int MaxCandidates = 1_000;
    private const long MaxTextCharacters = 256L * 1024 * 1024;
    private static readonly string[] names =
    [
        "http.server.request.duration", "http.client.request.duration", "db.client.operation.duration",
        "dotnet.process.cpu.time", "dotnet.process.memory.working_set", "dotnet.gc.collections",
        "dotnet.thread_pool.thread.count", "dotnet.thread_pool.queue.length",
        "netengine.task.executions", "netengine.task.retries", "netengine.task.duration"
    ];
    private static readonly int[] intervals = [1, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200];
    private static readonly JsonDocumentOptions documentOptions = new() { MaxDepth = 128 };
    private static readonly JsonSerializerOptions jsonOptions = new() { MaxDepth = 128 };


    /// <summary>按窗口生成最多 120 个时段，补读速率与基线，仅统计筛选窗口内跳过的异常点</summary>
    public async Task<MetricQueryResponse> QueryAsync(MetricQueryRequest request, CancellationToken cancellationToken)
    {

        var start = request.StartTime.ToUniversalTime();
        var end = request.EndTime.ToUniversalTime();
        var filterStart = QueryTime.Ceiling(start);
        var filterEnd = QueryTime.Ceiling(end);
        var interval = intervals.First(seconds => (end - start).TotalSeconds <= seconds * 120);
        var step = TimeSpan.FromSeconds(interval);
        var margin = TimeSpan.FromMinutes(10);
        var history = start - DateTimeOffset.MinValue < margin ? DateTimeOffset.MinValue : filterStart - margin;
        var lookahead = DateTimeOffset.MaxValue - end < margin ? DateTimeOffset.MaxValue : QueryTime.Floor(end + margin);
        var source = database.TelemetryMetric.Where(point => point.Timestamp >= history && point.Timestamp <= lookahead && names.Contains(point.Name) &&
            (point.Timestamp < filterEnd || (point.Name == "http.server.request.duration" || point.Name == "dotnet.process.cpu.time") &&
                (point.StartTime == null || point.StartTime < filterEnd)));
        var window = source.Where(point => point.Timestamp >= filterStart && point.Timestamp < filterEnd);
        var services = await window.Where(point => point.ServiceName != null && point.ServiceName != "")
            .Select(point => point.ServiceName!).Distinct().Order().Take(MaxCandidates + 1).ToArrayAsync(cancellationToken);
        var environments = await window.Where(point => point.Environment != null && point.Environment != "")
            .Select(point => point.Environment!).Distinct().Order().Take(MaxCandidates + 1).ToArrayAsync(cancellationToken);
        var service = string.IsNullOrWhiteSpace(request.Service) ? null : request.Service.Trim();
        var environment = string.IsNullOrWhiteSpace(request.Environment) ? null : request.Environment.Trim();
        var machine = string.IsNullOrWhiteSpace(request.MachineName) ? null : request.MachineName;
        var machines = await window.Where(point => (service == null || point.ServiceName == service) && (environment == null || point.Environment == environment))
            .Select(point => point.Resource).MachineNamesAsync(cancellationToken, MaxCandidates + 1);
        var coveredServices = new HashSet<string>(services, StringComparer.Ordinal);
        var coveredEnvironments = new HashSet<string>(environments, StringComparer.Ordinal);
        var coveredMachines = new HashSet<string>(machines, StringComparer.Ordinal);
        var points = source.Select(point => new
        {
            point.Id, point.Timestamp, point.StartTime, point.ServiceName, point.ServiceInstanceId, point.Environment,
            MachineName = ObservabilityDatabaseContext.MachineName(point.Resource),
            Namespace = ObservabilityDatabaseContext.ServiceNamespace(point.Resource),
            point.Scope, point.Name, point.Type, point.Unit, point.Temporality, point.IsMonotonic,
            point.Attributes, point.Flags, point.IntValue, point.DoubleValue, point.Histogram,
            Selected = (service == null || point.ServiceName == service) && (environment == null || point.Environment == environment) &&
                (machine == null || ObservabilityDatabaseContext.MachineName(point.Resource) == machine)
        });
        var skipped = 0;
        var incomplete = new HashSet<string>(StringComparer.Ordinal);
        var gaps = new HashSet<string>?[(int)Math.Ceiling((end - start) / step)];
        var throughput = new MetricRates(start, end, step);
        var cpu = new MetricRates(start, end, step);
        var summary = new MetricWindow();
        var current = new MetricWindow();
        var buckets = new List<MetricBucket>();
        var cursor = start;
        if (!await ReadPointsAsync(selected: true)) return OverLimit();
        var filtered = service != null || environment != null || machine != null;
        var truncated = filtered && !await ReadPointsAsync(selected: false);
        while (cursor < end)
        {
            var next = end - cursor <= step ? end : cursor + step;
            buckets.Add(current.Build(cursor, next));
            cursor = next;
            current = new();
        }
        for (var index = 0; index < buckets.Count; index++)
            buckets[index] = MetricWindow.Complete(buckets[index], gaps[index], throughput[index], cpu[index]);
        var total = MetricWindow.Complete(summary.Build(start, end), incomplete, throughput.Average(), cpu.Average());
        return new(Candidates(coveredServices), Candidates(coveredEnvironments), Candidates(coveredMachines), total, buckets, interval, [.. incomplete.Order(StringComparer.Ordinal)], skipped)
        {
            SourcesTruncated = truncated || coveredServices.Count > MaxCandidates || coveredEnvironments.Count > MaxCandidates || coveredMachines.Count > MaxCandidates
        };


        /// <summary>统计和其他来源的跨窗口候选分开限额，分别维护各自的累计基线</summary>
        async Task<bool> ReadPointsAsync(bool selected)
        {

            var query = selected ? points.Where(point => point.Selected) : points.Where(point => !point.Selected &&
                (point.Timestamp < filterStart || point.Timestamp >= filterEnd) &&
                (point.Name == "http.server.request.duration" || point.Name == "dotnet.process.cpu.time") &&
                ((services.Length <= MaxCandidates && point.ServiceName != null && point.ServiceName != "" && !services.Contains(point.ServiceName)) ||
                 (environments.Length <= MaxCandidates && point.Environment != null && point.Environment != "" && !environments.Contains(point.Environment)) ||
                 (machines.Length <= MaxCandidates && machine != null && (service == null || point.ServiceName == service) && (environment == null || point.Environment == environment) &&
                  point.MachineName != null && !machines.Contains(point.MachineName))));
            if (await query.OrderBy(point => point.Timestamp).Skip(MaxPoints).AnyAsync(cancellationToken)) return false;
            var samples = query.OrderBy(point => point.Timestamp).ThenByDescending(point => point.Id).Take(MaxPoints + 1);
            var previous = new Dictionary<Series, (DateTimeOffset Seen, Baseline? Valid)>();
            var read = 0;
            long characters = 0;
            await foreach (var point in samples.AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                characters += (long)point.Scope.Length + point.Attributes.Length + point.Unit.Length + (point.Histogram?.Length ?? 0)
                    + (point.ServiceInstanceId?.Length ?? 0) + (point.MachineName?.Length ?? 0) + (point.Namespace?.Length ?? 0);
                if (++read > MaxPoints || characters > MaxTextCharacters) return false;
                var outside = point.Timestamp >= end;
                var inWindow = !outside && point.Timestamp >= start;
                while (!outside && point.Timestamp - cursor >= step)
                {
                    buckets.Add(current.Build(cursor, cursor + step));
                    cursor += step;
                    current = new();
                }
                JsonElement tags;
                Series key;
                try
                {
                    tags = JsonSerializer.Deserialize<JsonElement>(point.Attributes, jsonOptions);
                    if (tags.ValueKind != JsonValueKind.Array) throw new JsonException();
                    if (point.Name == "db.client.operation.duration" && Tag(tags, "db.system.name") != "postgresql" && Tag(tags, "db.system") != "postgresql") continue;
                    key = new Series(string.IsNullOrEmpty(point.Namespace) ? null : point.Namespace, point.ServiceName, point.ServiceInstanceId, point.Environment, point.MachineName, CanonicalScope(point.Scope), point.Name, point.Type,
                        point.Unit, point.Temporality, point.IsMonotonic, CanonicalAttributes(tags));
                }
                catch (JsonException)
                {
                    if (inWindow) skipped++;
                    continue;
                }
                if (previous.TryGetValue(key, out var last))
                {
                    if (last.Seen == point.Timestamp || last.Valid?.Timestamp >= end) continue;
                }
                else if (previous.Count >= MaxSeries) return false;
                previous[key] = (point.Timestamp, last.Valid);
                if ((point.Flags & 1) != 0)
                {
                    if (inWindow)
                    {
                        current.RemoveSnapshot(key, point.Timestamp);
                        summary.RemoveSnapshot(key, point.Timestamp);
                    }
                    continue;
                }
                var prior = last.Valid?.StartTime == point.StartTime ? last.Valid : null;
                var cumulative = point.Temporality == 2 && (point.Type == "Histogram" || point.IsMonotonic == true);
                var missingBaseline = cumulative && prior == null && !(point.StartTime >= start && point.StartTime < point.Timestamp);
                if (!cumulative) prior = null;
                var since = cumulative ? prior?.Timestamp ?? point.StartTime : point.StartTime ?? last.Valid?.Timestamp;
                var duration = point.Name is "http.server.request.duration" or "http.client.request.duration" or "db.client.operation.duration" or "netengine.task.duration";
                var scale = point.Unit switch { "s" => 1000d, "ms" => 1d, "us" => 0.001d, "ns" => 0.000001d, _ => 0d };
                MetricHistogram? histogram = null;
                if (duration && point.Type == "Histogram" && scale != 0)
                {
                    try
                    {
                        histogram = MetricHistogram.Read(point.Histogram);
                    }
                    catch (JsonException)
                    {
                        if (inWindow) skipped++;
                        continue;
                    }
                }
                var number = duration ? null : Number(key, point.IntValue, point.DoubleValue, prior);
                if (duration ? histogram == null || histogram.Sum is double sum && (!double.IsFinite(sum) || sum < 0) : number == null)
                {
                    if (inWindow) skipped++;
                    continue;
                }
                previous[key] = (point.Timestamp, new Baseline(point.Timestamp, point.StartTime, point.IntValue, point.DoubleValue, histogram));
                if (point.Timestamp < start || outside && (missingBaseline || since == null || since >= end)) continue;
                if (outside)
                {
                    IncludeRateSource(key, (service == null || point.ServiceName == service) && (environment == null || point.Environment == environment));
                    if (!selected) continue;
                }

                if (histogram is { } sample)
                {
                    if (missingBaseline)
                    {
                        if (sample.Count > 0) MarkIncomplete(point.Name, point.StartTime, point.Timestamp);
                        continue;
                    }
                    if (prior?.Histogram is { } baseline) sample = sample.Difference(baseline);
                    if (point.Name == "http.server.request.duration") throughput.Add(sample.Count, since, point.Timestamp);
                    if (outside) continue;
                    var error = point.Name == "http.server.request.duration" && (Tag(tags, "error.type") is { Length: > 0 } ||
                        int.TryParse(Tag(tags, "http.response.status_code"), out var status) && status is >= 500 and < 600);
                    current.AddDuration(point.Name, sample, scale, error);
                    summary.AddDuration(point.Name, sample, scale, error);
                }
                else if (number is double value)
                {
                    if (missingBaseline)
                    {
                        if (value > 0) MarkIncomplete(point.Name, point.StartTime, point.Timestamp);
                        continue;
                    }
                    if (point.Name == "dotnet.process.cpu.time")
                    {
                        cpu.Add(value, since, point.Timestamp);
                        continue;
                    }
                    var failed = point.Name == "netengine.task.executions" && Tag(tags, "netengine.task.result") == "error";
                    current.AddNumber(key, point.Timestamp, value, failed);
                    summary.AddNumber(key, point.Timestamp, value, failed);
                }
            }
            return true;

        }


        /// <summary>只限制下拉候选数量，实际统计始终使用原始筛选条件</summary>
        static string[] Candidates(IEnumerable<string> values) => [.. values.Order(StringComparer.Ordinal).Take(MaxCandidates)];


        /// <summary>只提供可供缩小范围的窗口候选，丢弃所有未完成的统计</summary>
        MetricQueryResponse OverLimit() => new(Candidates(services), Candidates(environments), Candidates(machines), new MetricWindow().Build(start, end), [], interval, [], 0)
        {
            LimitExceeded = true,
            SourcesTruncated = services.Length > MaxCandidates || environments.Length > MaxCandidates || machines.Length > MaxCandidates
        };


        /// <summary>补充仅由跨窗口速率采样覆盖的服务、环境及对应机器</summary>
        void IncludeRateSource(Series series, bool matchesSource)
        {

            if (!string.IsNullOrEmpty(series.Service)) coveredServices.Add(series.Service);
            if (!string.IsNullOrEmpty(series.Environment)) coveredEnvironments.Add(series.Environment);
            if (matchesSource && !string.IsNullOrWhiteSpace(series.MachineName) && series.MachineName.Length <= 256) coveredMachines.Add(series.MachineName);

        }


        /// <summary>首次累计点之前的增量不明，后续可差分的时段不受影响</summary>
        void MarkIncomplete(string name, DateTimeOffset? startTime, DateTimeOffset timestamp)
        {

            incomplete.Add(name);
            var first = startTime is { } origin && origin > start ? (int)((origin - start).Ticks / step.Ticks) : 0;
            var last = (int)((timestamp - start).Ticks / step.Ticks);
            for (var index = first; index <= last; index++)
                (gaps[index] ??= new(StringComparer.Ordinal)).Add(name);

        }

    }


    /// <summary>保留整数差值精度，跳过非有限数及不符合固定指标类型的采样</summary>
    private static double? Number(Series point, long? intValue, double? doubleValue, Baseline? prior)
    {

        var snapshot = point.Name is "dotnet.process.memory.working_set" or "dotnet.thread_pool.thread.count" or "dotnet.thread_pool.queue.length";
        if (snapshot ? point.Type != "Gauge" && !(point.Type == "Sum" && point.Monotonic == false && point.Temporality == 2)
                 : point.Type != "Sum" || point.Monotonic != true) return null;
        if (point.Name == "dotnet.process.cpu.time" && point.Unit != "s" || point.Name == "dotnet.process.memory.working_set" && point.Unit != "By") return null;
        if (intValue is long integer && prior?.IntValue is long last && last >= 0 && integer >= last) return integer - last;
        var number = doubleValue ?? intValue;
        if (number is not double value || !double.IsFinite(value) || value < 0) return null;
        var before = prior?.DoubleValue ?? prior?.IntValue;
        return before >= 0 && value >= before ? value - before : value;

    }


    /// <summary>仅保留下一次差分所需的有效值，不持有原始资源和直方图 JSON</summary>
    private sealed record Baseline(DateTimeOffset Timestamp, DateTimeOffset? StartTime, long? IntValue, double? DoubleValue, MetricHistogram? Histogram);


    /// <summary>普通标签直接按原文排序，含嵌套键值集合时先规范化属性值</summary>
    private static string CanonicalAttributes(JsonElement tags)
    {

        var raw = tags.GetRawText();
        if (!raw.Contains("\"kvlistValue\"", StringComparison.Ordinal))
            return string.Join('\n', tags.EnumerateArray().Select(tag => tag.GetRawText()).Order(StringComparer.Ordinal));
        var attributes = JsonNode.Parse(raw, documentOptions: documentOptions)!.AsArray();
        SortAttributes(attributes);
        return attributes.ToJsonString(jsonOptions);

    }


    /// <summary>统一缺省与空采集范围，重排键值属性并保留版本和模式地址</summary>
    private static string CanonicalScope(string scope)
    {

        if (scope.Contains("\"name\"", StringComparison.Ordinal) && !scope.Contains("\"attributes\"", StringComparison.Ordinal)) return scope;
        if (JsonNode.Parse(scope, documentOptions: documentOptions) is not JsonObject metadata) return scope;
        metadata["data"] ??= new JsonObject();
        if (metadata["data"] is JsonObject data && data["attributes"] is JsonArray attributes)
            SortAttributes(attributes);
        return metadata.ToJsonString(jsonOptions);

    }


    /// <summary>先规范化子值，再按完整键值排序，保留重复键和类型</summary>
    private static void SortAttributes(JsonArray attributes)
    {

        foreach (var entry in attributes)
            if (entry is JsonObject pair) NormalizeValue(pair["value"]);
        if (attributes.Count < 2) return;
        var ordered = attributes.OrderBy(item => item?.ToJsonString(jsonOptions), StringComparer.Ordinal).ToArray();
        attributes.Clear();
        foreach (var item in ordered) attributes.Add(item);

    }


    /// <summary>递归处理 OTLP 键值集合，只遍历普通数组而不改变元素顺序</summary>
    private static void NormalizeValue(JsonNode? value)
    {

        if (value is not JsonObject typed) return;
        if (typed["kvlistValue"] is JsonObject map && map["values"] is JsonArray pairs)
            SortAttributes(pairs);
        else if (typed["arrayValue"] is JsonObject array && array["values"] is JsonArray items)
            foreach (var item in items) NormalizeValue(item);

    }


    /// <summary>提取固定语义属性中的字符串或整数</summary>
    private static string? Tag(JsonElement tags, string name)
    {

        foreach (var tag in tags.EnumerateArray())
        {
            if (!tag.TryGetProperty("key", out var key) || !key.ValueEquals(name) || !tag.TryGetProperty("value", out var value)) continue;
            if (value.TryGetProperty("stringValue", out var text)) return text.GetString();
            if (value.TryGetProperty("intValue", out var integer)) return integer.ToString();
        }
        return null;

    }


    /// <summary>按命名空间区分同名服务实例，供累计差分、重发去重和瞬时值更新共用</summary>
    internal sealed record Series(string? Namespace, string? Service, string? Instance, string? Environment, string? MachineName, string Scope, string Name, string Type, string Unit, int? Temporality, bool? Monotonic, string Attributes);

}