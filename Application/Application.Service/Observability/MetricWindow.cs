using Application.Model.Observability;

namespace Application.Service.Observability;

/// <summary>收集单个采样窗口的有效增量和每条瞬时序列的最后一个值</summary>
internal sealed class MetricWindow
{

    private readonly MetricHistogram.Distribution server = new(), client = new(), database = new(), task = new();
    private static readonly TimeSpan snapshotLifetime = TimeSpan.FromMinutes(2);
    private readonly Dictionary<MetricQueryService.Series, (DateTimeOffset Time, double Value)> snapshots = [];
    private readonly Dictionary<string, DateTimeOffset> latestSnapshots = [];
    private double? collections, executions, retries;
    private double errors, failures;


    /// <summary>按指标来源合并耗时，服务端请求的错误数使用同一批样本</summary>
    internal void AddDuration(string name, MetricHistogram sample, double scale, bool error)
    {

        switch (name)
        {
            case "http.server.request.duration":
                server.Add(sample, scale, true);
                if (error) errors += sample.Count;
                break;
            case "http.client.request.duration": client.Add(sample, scale); break;
            case "db.client.operation.duration": database.Add(sample, scale); break;
            case "netengine.task.duration": task.Add(sample, scale); break;
        }

    }


    /// <summary>累加计数变化量，按采样时间记录进程内存和线程池的最新快照</summary>
    internal void AddNumber(MetricQueryService.Series series, DateTimeOffset time, double value, bool failed)
    {

        switch (series.Name)
        {
            case "dotnet.gc.collections": collections = (collections ?? 0) + value; break;
            case "netengine.task.executions":
                executions = (executions ?? 0) + value;
                if (failed) failures += value;
                break;
            case "netengine.task.retries": retries = (retries ?? 0) + value; break;
            default:
                snapshots[series] = (time, value);
                latestSnapshots[series.Name] = time;
                break;
        }

    }


    /// <summary>无记录标记立即使所在序列失效，并推进该指标的采样时间</summary>
    internal void RemoveSnapshot(MetricQueryService.Series series, DateTimeOffset time)
    {

        snapshots.Remove(series);
        latestSnapshots[series.Name] = time;

    }


    /// <summary>以该指标最后采样为准，排除已静默两个默认导出周期的历史实例</summary>
    private double? Snapshot(string name)
    {

        if (!latestSnapshots.TryGetValue(name, out var latest)) return null;
        double? total = null;
        foreach (var (series, snapshot) in snapshots)
            if (series.Name == name && latest - snapshot.Time < snapshotLifetime) total = (total ?? 0) + snapshot.Value;
        return total;

    }


    /// <summary>保存按采样结束时间计入的统计和快照，速率在完整扫描后填入</summary>
    internal MetricBucket Build(DateTimeOffset start, DateTimeOffset end) => new(start, end, server.Total, null,
        server.Total > 0 ? errors * 100 / server.Total : null, server.Average, server.Percentile(0.95), server.Percentile(0.99), null,
        Snapshot("dotnet.process.memory.working_set") / 1048576, collections, Snapshot("dotnet.thread_pool.thread.count"), Snapshot("dotnet.thread_pool.queue.length"),
        database.Total, database.Average, client.Total, client.Average, executions, executions.HasValue ? failures : null, retries, task.Average);


    /// <summary>汇总和分桶共用基线缺失规则，保留已确认的正增量并隐藏无法确认的零值及错误率</summary>
    internal static MetricBucket Complete(MetricBucket bucket, HashSet<string>? incomplete, double? qps, double? cpu)
    {

        double? Known(string name, double? value) => value == 0 && incomplete?.Contains(name) == true ? null : value;

        return bucket with
        {
            Requests = Known("http.server.request.duration", bucket.Requests),
            Qps = Known("http.server.request.duration", qps),
            ErrorPercent = incomplete?.Contains("http.server.request.duration") == true ? null : bucket.ErrorPercent,
            CpuCores = Known("dotnet.process.cpu.time", cpu),
            Collections = Known("dotnet.gc.collections", bucket.Collections),
            DatabaseCalls = Known("db.client.operation.duration", bucket.DatabaseCalls),
            ClientCalls = Known("http.client.request.duration", bucket.ClientCalls),
            Executions = Known("netengine.task.executions", bucket.Executions),
            Failures = Known("netengine.task.executions", bucket.Failures),
            Retries = Known("netengine.task.retries", bucket.Retries)
        };

    }

}