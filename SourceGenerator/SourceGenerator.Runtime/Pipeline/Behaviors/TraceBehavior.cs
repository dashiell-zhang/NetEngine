using System.Diagnostics;
using TraceOptions = SourceGenerator.Runtime.Options.TraceOptions;

namespace SourceGenerator.Runtime.Pipeline.Behaviors;

/// <summary>
/// 为业务调用创建内部链路节点，不读取参数、返回值或异常文本
/// </summary>
public sealed class TraceBehavior : IInvocationAsyncBehavior, IInvocationBehavior
{

    /// <summary>
    /// 业务方法使用的活动源名称，供宿主订阅
    /// </summary>
    public const string SourceName = "NetEngine.Business";

    private static readonly ActivitySource source = new(SourceName);


    /// <summary>
    /// 保存单次同步调用或流枚举拥有的活动及其外层上下文
    /// </summary>
    private sealed class TraceState(Activity activity, Activity? previous)
    {

        /// <summary>
        /// 当前调用创建的活动
        /// </summary>
        public Activity Activity { get; } = activity;


        /// <summary>
        /// 创建活动之前的外层上下文
        /// </summary>
        public Activity? Previous { get; } = previous;

    }


    /// <summary>
    /// 每次进入异步行为时单独追踪后续调用，包含重试行为的各次尝试
    /// </summary>
    public async ValueTask<T> InvokeAsync<T>(InvocationContext ctx, Func<ValueTask<T>> next)
    {

        var previous = Activity.Current;
        var activity = Start(ctx, previous);
        if (activity is null)
            return await next();

        try
        {
            return await next();
        }
        catch (Exception ex)
        {
            RecordFailure(activity, ex);
            throw;
        }
        finally
        {
            Stop(activity, previous);
        }

    }


    /// <summary>
    /// 进入同步调用或开始枚举时记录本次创建的活动
    /// </summary>
    public void OnBefore(InvocationContext ctx)
    {

        var previous = Activity.Current;
        if (Start(ctx, previous) is { } activity)
            ctx.SetFeature(new TraceState(activity, previous));

    }


    /// <summary>
    /// 流在调用方的执行上下文中恢复时重新进入本次枚举的活动
    /// </summary>
    public static void ResumeStream(InvocationContext ctx)
    {

        if (ctx.GetFeature<TraceState>() is { } state)
            Activity.Current = state.Activity;

    }


    /// <summary>
    /// 同步调用或枚举正常结束时关闭本次活动
    /// </summary>
    public void OnAfter(InvocationContext ctx, object? result)
    {

        if (ctx.GetFeature<TraceState>() is { } state)
            Stop(state.Activity, state.Previous);

    }


    /// <summary>
    /// 同步调用或枚举异常时区分取消和故障并结束本次活动
    /// </summary>
    public void OnException(InvocationContext ctx, Exception ex)
    {

        if (ctx.GetFeature<TraceState>() is not { } state)
            return;

        RecordFailure(state.Activity, ex);
        Stop(state.Activity, state.Previous);

    }


    /// <summary>
    /// 在当前链路下创建活动，监听器故障时恢复原上下文并继续业务调用
    /// </summary>
    private static Activity? Start(InvocationContext ctx, Activity? previous)
    {

        try
        {
            return source.StartActivity(ctx.GetFeature<TraceOptions>()?.Name ?? ctx.Method, ActivityKind.Internal);
        }
        catch (Exception ex)
        {
            Activity.Current = previous;
            Debug.WriteLine($"业务追踪活动启动失败 {ex.GetType().Name}");
            return null;
        }

    }


    /// <summary>
    /// 只记录故障类型，区分主动取消与取消异常包装的超时
    /// </summary>
    private static void RecordFailure(Activity activity, Exception exception)
    {

        if (!activity.IsAllDataRequested)
            return;

        if (exception is OperationCanceledException { InnerException: not TimeoutException })
        {
            activity.SetTag("netengine.cancelled", true);
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error);
        activity.SetTag("error.type", exception.GetType().FullName);

    }


    /// <summary>
    /// 结束活动并隔离监听器故障，保留业务返回值或原始异常
    /// </summary>
    private static void Stop(Activity activity, Activity? previous)
    {

        try
        {
            activity.Dispose();
        }
        catch (Exception ex)
        {
            Activity.Current = previous;
            Debug.WriteLine($"业务追踪活动结束失败 {ex.GetType().Name}");
        }

    }

}
