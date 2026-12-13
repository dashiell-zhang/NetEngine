using Microsoft.Extensions.Logging;
using SourceGenerator.Runtime.Options;

namespace SourceGenerator.Runtime.Pipeline.Behaviors;

/// <summary>
/// 为标注的方法提供自动重试能力，执行出现异常时按配置次数重试
/// </summary>
public sealed class RetryBehavior : IInvocationAsyncBehavior
{

    /// <summary>
    /// 对后续调用的非取消异常按照配置执行重试
    /// </summary>
    /// <typeparam name="T">调用返回值类型</typeparam>
    /// <param name="ctx">当前调用上下文</param>
    /// <param name="next">后续行为或目标方法</param>
    /// <returns>最终成功调用的返回值</returns>
    public async ValueTask<T> InvokeAsync<T>(InvocationContext ctx, Func<ValueTask<T>> next)
    {

        var opt = ctx.GetFeature<RetryOptions>();
        var maxRetries = opt?.MaxRetries ?? 3;
        var delaySeconds = opt?.DelaySeconds ?? 0;

        if (maxRetries < 0)
            throw new ArgumentOutOfRangeException(nameof(RetryOptions.MaxRetries), maxRetries, "MaxRetries 不能小于 0");

        if (delaySeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(RetryOptions.DelaySeconds), delaySeconds, "DelaySeconds 不能小于 0");

        if (maxRetries == 0) return await next();

        var maxExecutions = (long)maxRetries + 1;
        long execution = 1;

        while (true)
        {
            try
            {
                return await next();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (execution >= maxExecutions)
                {
                    try
                    {
                        if (ctx.Logger?.IsEnabled(LogLevel.Error) == true)
                            ctx.Logger.LogError("Retry exhausted executions={Execution}/{MaxExecutions} method={Method} invocationId={InvocationId}: {ErrorMessage}", execution, maxExecutions, ctx.Method, ctx.InvocationId, ex.Message);
                    }
                    catch (Exception)
                    {
                        // 日志异常不能覆盖最后一次业务异常
                    }

                    throw;
                }

                ctx.CancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (ctx.Logger?.IsEnabled(LogLevel.Warning) == true)
                        ctx.Logger.LogWarning("Retry scheduled retry={Retry}/{MaxRetries} nextExecution={NextExecution}/{MaxExecutions} method={Method} invocationId={InvocationId}: {ErrorMessage}", execution, maxRetries, execution + 1, maxExecutions, ctx.Method, ctx.InvocationId, ex.Message);
                }
                catch (Exception)
                {
                    // 日志异常不能中断下一次重试
                }

                if (delaySeconds > 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), ctx.CancellationToken);
                }

                execution++;
            }
        }

    }

}
