using Microsoft.EntityFrameworkCore;
using Npgsql;
using Observability.Core.Tracing;
using QueueTask.Database.Models;
using Repository.Core.Diagnostics;
using System.Diagnostics;
using System.Globalization;

namespace QueueTask.Database.Tracing;

/// <summary>
/// 管理单个业务上下文的队列生产节点和传播策略
/// </summary>
public sealed class QueueTaskTracing<TContext> : IDisposable where TContext : DbContext
{

    /// <summary>
    /// 按宿主启动配置决定是否创建生产源和持久化拦截器
    /// </summary>
    internal QueueTaskTracing(bool enabled, bool propagateContext)
    {

        if (enabled)
        {
            Source = new ActivitySource("NetEngine.Tasks");
            if (propagateContext)
            {
                Interceptor = new QueueTaskTraceInterceptor();
            }
        }

    }


    /// <summary>
    /// 本模块的队列追踪源，关闭追踪时不创建
    /// </summary>
    internal ActivitySource? Source { get; }


    /// <summary>
    /// 本库的队列任务是否启用追踪
    /// </summary>
    public bool Enabled => Source is not null;


    /// <summary>
    /// 仅在需要跨进程传播时挂载附表写入
    /// </summary>
    internal QueueTaskTraceInterceptor? Interceptor { get; }


    /// <summary>
    /// 创建生产节点，子树收尾触发的回调用所属父任务的入队来源并链接实际触发者
    /// </summary>
    internal MessagingActivity StartProducer(string name, ActivityContext? callbackParent = null)
    {

        if (Source is null || !Source.HasListeners())
        {
            return default;
        }

        var links = callbackParent.HasValue && Activity.Current is { } current ? new[] { new ActivityLink(current.Context) } : null;
        var scope = new MessagingActivity(Source, "QueueTask.Enqueue " + name, ActivityKind.Producer, callbackParent, links);
        scope.Activity?.SetTag("messaging.system", "netengine");
        scope.Activity?.SetTag("messaging.operation.type", "send");
        scope.Activity?.SetTag("messaging.destination.name", name);
        return scope;

    }


    /// <summary>
    /// 回调任务由子树收尾直接创建，保留实际调用者的上下文供后续父级收尾使用
    /// </summary>
    internal async Task CaptureCallbackAsync(TContext db, Models.QueueTask callback, long? ownerId, CancellationToken cancellationToken)
    {

        ActivityContext? parent = ownerId is long id ? await ReadParentAsync(db, id, cancellationToken) : null;
        using var scope = StartProducer(callback.Name, parent);
        Capture(db, callback, scope.Activity);

    }


    /// <summary>
    /// 在入队现场保存对应节点的标识，待主记录成功写入后再处理附表
    /// </summary>
    internal void Capture(TContext db, Models.QueueTask task, Activity? activity)
    {

        activity?.SetTag("messaging.message.id", task.Id.ToString(CultureInfo.InvariantCulture));
        if (Interceptor is not null && W3CTraceContext.TryGet(activity, out var parent, out var state))
        {
            Interceptor.Enqueue(db.Database.CurrentTransaction!, task, parent, state);
        }

    }


    /// <summary>
    /// 按任务主键读取原始入队信息，读取附表失败时不改变主表的任务状态
    /// </summary>
    internal async Task<ActivityContext> ReadParentAsync(TContext db, long queueTaskId, CancellationToken cancellationToken)
    {

        if (Interceptor is null)
        {
            return default;
        }

        // 子树回调的读取位于完成事务内，附表读取错误也必须恢复保存点
        const string savepoint = "queue_task_trace_read";
        var transaction = db.Database.CurrentTransaction;
        if (transaction is not null)
        {
            if (!transaction.SupportsSavepoints)
            {
                return default;
            }

            await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        }

        ActivityContext parent = default;
        try
        {
            var trace = await db.Set<QueueTaskTrace>().AsNoTracking().SingleOrDefaultAsync(item => item.Id == queueTaskId, cancellationToken);
            if (trace is not null)
            {
                parent = W3CTraceContext.Parse(trace.TraceParent, trace.TraceState);
            }
        }
        catch (PostgresException exception) when (TraceTableDiagnostics.IsTraceError(exception))
        {
            if (transaction is not null)
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            }
            Interceptor.Diagnostics.ReportFailure(exception);
        }

        if (transaction is not null)
        {
            await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return parent;

    }


    /// <summary>
    /// 随宿主释放队列追踪源
    /// </summary>
    public void Dispose()
    {

        Source?.Dispose();

    }

}
