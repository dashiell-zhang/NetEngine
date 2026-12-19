using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Reflection;

namespace TaskService.Core.Diagnostics;

/// <summary>
/// 跟踪一次已开始的任务，计时与链路采样相互独立
/// </summary>
internal sealed class TaskExecution : IDisposable
{

    /// <summary>
    /// 在首次跟踪任务时创建执行节点的追踪源
    /// </summary>
    private static class Traces
    {

        internal static readonly ActivitySource Source = new("NetEngine.Tasks");

    }


    /// <summary>
    /// 按任务类型和声明名称聚合，避免以实例 ID 生成指标序列
    /// </summary>
    private static class Metrics
    {

        private static readonly Meter Meter = new("NetEngine.Tasks");
        internal static readonly Counter<long> Executions = Meter.CreateCounter<long>("netengine.task.executions", "{execution}");
        internal static readonly Counter<long> Retries = Meter.CreateCounter<long>("netengine.task.retries", "{retry}");
        internal static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("netengine.task.duration", "s");

    }


    private readonly string name;
    private readonly string type;
    private readonly int attempt;
    private readonly bool trace;
    private readonly bool measure;
    private readonly long started;
    private readonly Activity? previous;
    private readonly Activity? activity;
    private string result = "success";


    /// <summary>
    /// 定时任务创建根节点，队列消费者只接续指定的入队上下文
    /// </summary>
    internal TaskExecution(string name, bool trace, bool measure, long? queueTaskId = null, int attempt = 1, ActivityContext parent = default)
    {

        this.name = name;
        this.trace = trace;
        this.measure = measure;
        this.attempt = attempt;
        type = queueTaskId.HasValue ? "queue" : "schedule";
        if (measure)
        {
            started = Stopwatch.GetTimestamp();
        }
        if (!trace)
        {
            return;
        }

        previous = Activity.Current;
        try
        {
            Activity.Current = null;
            if (queueTaskId is long id)
            {
                activity = Traces.Source.StartActivity("QueueTask.Execute " + name, ActivityKind.Consumer, parent);
                activity?.SetTag("messaging.system", "netengine");
                activity?.SetTag("messaging.operation.type", "process");
                activity?.SetTag("messaging.destination.name", name);
                activity?.SetTag("messaging.message.id", id.ToString(CultureInfo.InvariantCulture));
                activity?.SetTag("netengine.task.attempt", attempt);
            }
            else
            {
                activity = Traces.Source.StartActivity("ScheduleTask.Execute " + name);
            }

            activity?.SetTag("netengine.task.type", type);
            activity?.SetTag("netengine.task.name", name);
        }
        catch (Exception)
        {
            // 外部监听器启动失败时仍执行任务，避免遗留未完整启动的节点
            Activity.Current = previous;
        }

    }


    /// <summary>
    /// 将取消异常包装的超时计为失败，保留原始异常类型而不导出异常正文
    /// </summary>
    internal void Fail(Exception? exception = null)
    {

        if (exception is TargetInvocationException { InnerException: { } inner })
        {
            exception = inner;
        }

        result = exception is OperationCanceledException { InnerException: not TimeoutException } ? "canceled" : "error";
        if (result == "error")
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("error.type", exception?.GetType().FullName ?? "missing_parameter");
        }

    }


    /// <summary>
    /// 记录执行结果、取消标记与耗时，释放任务节点并恢复调用环境
    /// </summary>
    public void Dispose()
    {

        try
        {
            activity?.SetTag("netengine.task.result", result);
            if (result == "canceled")
                activity?.SetTag("netengine.cancelled", true);
            activity?.Dispose();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"任务追踪结束失败 {exception.GetType().Name}");
        }
        finally
        {
            if (trace)
            {
                Activity.Current = previous;
            }
        }

        if (measure)
        {
            try
            {
                RecordMetrics();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"任务指标记录失败 {exception.GetType().Name}");
            }
        }

    }


    /// <summary>
    /// 按声明名和执行结果记录次数、耗时及本轮重试
    /// </summary>
    private void RecordMetrics()
    {

        TagList tags = new()
        {
            { "netengine.task.name", name },
            { "netengine.task.type", type },
            { "netengine.task.result", result }
        };
        Metrics.Executions.Add(1, tags);
        Metrics.Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
        if (attempt > 1)
        {
            Metrics.Retries.Add(1, tags);
        }

    }

}
