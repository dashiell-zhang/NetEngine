using DistributedLock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SourceGenerator.Runtime.Options;
using SourceGenerator.Runtime.Pipeline.Internal;

namespace SourceGenerator.Runtime.Pipeline.Behaviors;

/// <summary>
/// 为标注的方法提供基于分布式锁的并发数限制（按方法入参作为 key）
/// </summary>
public sealed class ConcurrencyLimitBehavior : IInvocationAsyncBehavior
{

    /// <summary>
    /// 根据配置获取分布式锁并在锁范围内执行后续调用
    /// </summary>
    /// <typeparam name="T">调用返回值类型</typeparam>
    /// <param name="ctx">当前调用上下文</param>
    /// <param name="next">后续行为或目标方法</param>
    /// <returns>后续调用返回值</returns>
    public async ValueTask<T> InvokeAsync<T>(InvocationContext ctx, Func<ValueTask<T>> next)
    {

        var opt = ctx.GetFeature<ConcurrencyLimitOptions>();
        if (opt is null) return await next();

        var lockSvc = ctx.ServiceProvider?.GetService<IDistributedLock>();

        if (lockSvc is null)
        {
            throw new InvalidOperationException($"方法 {ctx.Method} 使用了并发限制，但未注册 IDistributedLock 服务");
        }

        var semaphore = opt.Semaphore <= 0 ? 1 : opt.Semaphore;
        var expiry = opt.ExpirySeconds <= 0 ? TimeSpan.FromMinutes(1) : TimeSpan.FromSeconds(opt.ExpirySeconds);

        if (opt.IsUseParameter && (!ctx.IsArgumentsKeyComplete || ctx.ArgumentsKey is null))
        {
            throw new InvalidOperationException($"方法 {ctx.Method} 的参数无法生成稳定的并发限制键");
        }

        var key = "ConcurrencyLimit_" + InvocationKey.ComposeHash(ctx, opt.IsUseParameter);

        ctx.CancellationToken.ThrowIfCancellationRequested();

        IDistributedLockHandle? handle = null;
        DistributedLockLeaseRenewer? leaseRenewer = null;
        try
        {
            if (opt.IsBlock)
            {
                handle = await lockSvc.TryLockAsync(key, expiry, semaphore, ctx.CancellationToken);
                if (handle is null)
                {
                    if (ctx.Logger?.IsEnabled(LogLevel.Information) == true)
                        ctx.Logger.LogInformation("ConcurrencyLimit blocked method={Method} invocationId={InvocationId}", ctx.Method, ctx.InvocationId);

                    throw new InvalidOperationException("请勿频繁操作");
                }
            }
            else
            {
                handle = await lockSvc.LockAsync(key, expiry, semaphore, ctx.CancellationToken);
            }

            leaseRenewer = new DistributedLockLeaseRenewer(lockSvc, handle, expiry, key, ctx.Method, ctx.InvocationId, ctx.Logger);

            if (ctx.Logger?.IsEnabled(LogLevel.Information) == true)
                ctx.Logger.LogInformation("ConcurrencyLimit acquired method={Method} invocationId={InvocationId} semaphore={Semaphore} expirySeconds={ExpirySeconds}", ctx.Method, ctx.InvocationId, semaphore, expiry.TotalSeconds);

            ctx.CancellationToken.ThrowIfCancellationRequested();
            return await next();
        }
        finally
        {
            if (handle is not null)
            {
                if (leaseRenewer is not null)
                {
                    await leaseRenewer.StopAsync();
                }

                Exception? releaseError = null;
                try
                {
                    await handle.DisposeAsync();
                }
                catch (Exception ex)
                {
                    releaseError = ex;
                }

                LogReleaseResult(ctx, releaseError);
            }
        }

    }


    /// <summary>
    /// 记录锁释放结果并隔离日志异常
    /// </summary>
    private static void LogReleaseResult(InvocationContext ctx, Exception? releaseError)
    {

        try
        {
            if (releaseError is null)
            {
                if (ctx.Logger?.IsEnabled(LogLevel.Information) == true)
                    ctx.Logger.LogInformation("ConcurrencyLimit released method={Method} invocationId={InvocationId}", ctx.Method, ctx.InvocationId);
            }
            else if (ctx.Logger?.IsEnabled(LogLevel.Error) == true)
            {
                ctx.Logger.LogError(releaseError, "ConcurrencyLimit release error method={Method} invocationId={InvocationId}", ctx.Method, ctx.InvocationId);
            }
        }
        catch (Exception)
        {
            // 收尾日志异常不能覆盖业务返回值或原始异常
        }

    }


}
