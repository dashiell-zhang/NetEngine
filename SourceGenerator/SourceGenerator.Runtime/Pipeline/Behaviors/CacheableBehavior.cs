using DistributedLock;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using SourceGenerator.Runtime.Pipeline.Internal;
using SourceGenerator.Runtime.Serialization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace SourceGenerator.Runtime.Pipeline.Behaviors;

/// <summary>
/// 为可缓存的调用提供基于分布式缓存的结果缓存行为
/// </summary>
public sealed class CacheableBehavior : IInvocationAsyncBehavior
{

    /// <summary>
    /// 缓存回源保护锁的默认租约时长
    /// </summary>
    private static readonly TimeSpan CacheLockExpiry = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 首次写缓存时保留调用方配置的 JSON 契约，只在集合开始枚举前检查实际类型
    /// </summary>
    private static readonly Lazy<JsonSerializerOptions> CacheWriteOptions = new(() =>
    {
        JsonUtil.JsonOpts.MakeReadOnly(populateMissingResolver: true);
        return new JsonSerializerOptions(JsonUtil.JsonOpts)
        {
            TypeInfoResolver = JsonUtil.JsonOpts.TypeInfoResolver!.WithAddedModifier(info =>
            {
                if (info.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary)
                {
                    var before = info.OnSerializing;
                    info.OnSerializing = value =>
                    {
                        if (JsonUtil.IsUnenumeratedSequence(value.GetType()))
                            throw new UncacheableSequenceException();

                        before?.Invoke(value);
                    };
                }
            })
        };
    });


    /// <summary>
    /// 终止本次缓存序列化，让调用方自行读取延迟结果
    /// </summary>
    private sealed class UncacheableSequenceException : Exception { }

    /// <summary>
    /// 尝试从缓存中读取结果 未命中时调用下游并将结果写入缓存
    /// </summary>
    public async ValueTask<T> InvokeAsync<T>(InvocationContext ctx, Func<ValueTask<T>> next)
    {

        var cache = ctx.GetFeature<Options.CacheableOptions>();

        if (cache is null || !ctx.HasReturnValue)
        {
            return await next();
        }

        if (cache.TtlSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(Options.CacheableOptions.TtlSeconds), cache.TtlSeconds, "TtlSeconds 必须大于 0");

        var cacheSvc = ctx.ServiceProvider?.GetService(typeof(IDistributedCache)) as IDistributedCache;
        if (cacheSvc is null)
        {
            throw new InvalidOperationException($"方法 {ctx.Method} 使用了缓存，但未注册 IDistributedCache 服务");
        }

        var lockSvc = ctx.ServiceProvider?.GetService(typeof(IDistributedLock)) as IDistributedLock;
        if (lockSvc is null)
        {
            throw new InvalidOperationException($"方法 {ctx.Method} 使用了缓存，但未注册 IDistributedLock 服务");
        }

        if (!ctx.IsArgumentsKeyComplete || ctx.ArgumentsKey is null)
        {
            if (ctx.Logger?.IsEnabled(LogLevel.Warning) == true)
                ctx.Logger.LogWarning("Cache bypassed because arguments key is incomplete method={Method} invocationId={InvocationId}", ctx.Method, ctx.InvocationId);

            return await next();
        }

        var keyHash = InvocationKey.ComposeHash(ctx, includeArguments: true);
        var cacheKey = ComposeCacheKey(keyHash);

        ctx.CancellationToken.ThrowIfCancellationRequested();
        var get = await TryGetAsync<T>(cacheSvc, cacheKey, ctx.Logger, ctx.Method, ctx.InvocationId, ctx.CancellationToken);
        if (get.hit) return get.value;

        var lockKey = ComposeLockKey(keyHash);
        IDistributedLockHandle lockHandle;

        ctx.CancellationToken.ThrowIfCancellationRequested();

        try
        {
            lockHandle = await lockSvc.LockAsync(lockKey, CacheLockExpiry, cancellationToken: ctx.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ctx.Logger?.IsEnabled(LogLevel.Warning) == true)
                ctx.Logger.LogWarning("Cache stampede lock error method={Method} invocationId={InvocationId}: {ErrorMessage}", ctx.Method, ctx.InvocationId, ex.Message);

            return await ExecuteAndSetAsync(cacheSvc, next, cacheKey, cache, ctx.Logger, ctx.Method, ctx.InvocationId, ctx.CancellationToken);
        }

        var leaseRenewer = new DistributedLockLeaseRenewer(lockSvc, lockHandle, CacheLockExpiry, lockKey, ctx.Method, ctx.InvocationId, ctx.Logger);

        try
        {
            if (ctx.Logger?.IsEnabled(LogLevel.Information) == true)
                ctx.Logger.LogInformation("Cache stampede lock acquired method={Method} invocationId={InvocationId}", ctx.Method, ctx.InvocationId);

            ctx.CancellationToken.ThrowIfCancellationRequested();
            get = await TryGetAsync<T>(cacheSvc, cacheKey, ctx.Logger, ctx.Method, ctx.InvocationId, ctx.CancellationToken);
            if (get.hit) return get.value;

            return await ExecuteAndSetAsync(cacheSvc, next, cacheKey, cache, ctx.Logger, ctx.Method, ctx.InvocationId, ctx.CancellationToken);
        }
        finally
        {
            await leaseRenewer.StopAsync();

            Exception? releaseError = null;
            try
            {
                await lockHandle.DisposeAsync();
            }
            catch (Exception ex)
            {
                releaseError = ex;
            }

            LogReleaseResult(ctx, releaseError);
        }

    }


    /// <summary>
    /// 记录缓存回源锁的释放结果并隔离日志异常
    /// </summary>
    private static void LogReleaseResult(InvocationContext ctx, Exception? releaseError)
    {

        try
        {
            if (releaseError is null)
            {
                if (ctx.Logger?.IsEnabled(LogLevel.Information) == true)
                    ctx.Logger.LogInformation("Cache stampede lock released method={Method} invocationId={InvocationId}", ctx.Method, ctx.InvocationId);
            }
            else if (ctx.Logger?.IsEnabled(LogLevel.Error) == true)
            {
                ctx.Logger.LogError(releaseError, "Cache stampede lock release error method={Method} invocationId={InvocationId}", ctx.Method, ctx.InvocationId);
            }
        }
        catch (Exception)
        {
            // 收尾日志异常不能覆盖业务返回值或原始异常
        }

    }


    /// <summary>
    /// 生成当前调用摘要对应的缓存键
    /// </summary>
    private static string ComposeCacheKey(string keyHash)
        => "CacheData_" + keyHash;


    /// <summary>
    /// 生成当前调用摘要对应的防击穿锁键
    /// </summary>
    private static string ComposeLockKey(string keyHash)
        => "CacheDataLock_" + keyHash;


    /// <summary>
    /// 执行业务回源并在成功后尝试写入缓存
    /// </summary>
    /// <typeparam name="T">调用返回值类型</typeparam>
    /// <param name="cacheSvc">分布式缓存服务</param>
    /// <param name="next">后续行为或目标方法</param>
    /// <param name="cacheKey">结果缓存键</param>
    /// <param name="cache">缓存行为配置</param>
    /// <param name="logger">调用日志记录器</param>
    /// <param name="method">调用方法名称</param>
    /// <param name="invocationId">代理调用标识</param>
    /// <param name="cancellationToken">调用取消令牌</param>
    /// <returns>业务方法返回结果</returns>
    private static async ValueTask<T> ExecuteAndSetAsync<T>(IDistributedCache cacheSvc, Func<ValueTask<T>> next, string cacheKey, Options.CacheableOptions cache, ILogger? logger, string method, Guid invocationId, CancellationToken cancellationToken)
    {

        cancellationToken.ThrowIfCancellationRequested();
        var result = await next();
        await SetAsync(cacheSvc, cacheKey, cache, logger, method, invocationId, result, cancellationToken);
        return result;

    }


    /// <summary>
    /// 尝试从分布式缓存中读取结果 返回是否命中及对应值
    /// </summary>
    private static async Task<(bool hit, T value)> TryGetAsync<T>(IDistributedCache cacheSvc, string cacheKey, ILogger? logger, string method, Guid invocationId, CancellationToken cancellationToken)
    {

        try
        {
            var json = await cacheSvc.GetStringAsync(cacheKey, cancellationToken);
            if (json is null) return (false, default!);

            var result = JsonSerializer.Deserialize<T>(json, JsonUtil.JsonOpts);

            if (logger?.IsEnabled(LogLevel.Information) == true)
                logger.LogInformation("Cache hit method={Method} invocationId={InvocationId}", method, invocationId);

            return (true, result!);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger?.IsEnabled(LogLevel.Information) == true)
                logger.LogInformation("Cache read error method={Method} invocationId={InvocationId}: {ErrorMessage}", method, invocationId, ex.Message);
            
            return (false, default!);
        }
    }


    /// <summary>
    /// 在业务成功后尽力将返回结果写入分布式缓存
    /// </summary>
    /// <typeparam name="T">调用返回值类型</typeparam>
    /// <param name="cacheSvc">分布式缓存服务</param>
    /// <param name="cacheKey">结果缓存键</param>
    /// <param name="cache">缓存行为配置</param>
    /// <param name="logger">调用日志记录器</param>
    /// <param name="method">调用方法名称</param>
    /// <param name="invocationId">代理调用标识</param>
    /// <param name="value">业务方法返回结果</param>
    /// <param name="cancellationToken">调用取消令牌</param>
    private static async Task SetAsync<T>(IDistributedCache cacheSvc, string cacheKey, Options.CacheableOptions cache, ILogger? logger, string method, Guid invocationId, T value, CancellationToken cancellationToken)
    {

        if (cancellationToken.IsCancellationRequested)
        {
            if (logger?.IsEnabled(LogLevel.Information) == true)
                logger.LogInformation("Cache write skipped because request was canceled after method completed method={Method} invocationId={InvocationId}", method, invocationId);

            return;
        }

        try
        {
            var json = JsonSerializer.Serialize(value, CacheWriteOptions.Value);
            await cacheSvc.SetStringAsync(cacheKey, json, new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(cache.TtlSeconds)
            }, cancellationToken);

            if (logger?.IsEnabled(LogLevel.Information) == true)
                logger.LogInformation("Cache set method={Method} invocationId={InvocationId} ttl={TtlSeconds}", method, invocationId, cache.TtlSeconds);
        }
        catch (UncacheableSequenceException)
        {
            // 结果仍由调用方持有，未完成的 JSON 不写入缓存
        }
        catch (OperationCanceledException)
        {
            if (logger?.IsEnabled(LogLevel.Information) == true)
                logger.LogInformation("Cache write canceled after method completed method={Method} invocationId={InvocationId}", method, invocationId);
        }
        catch (Exception ex)
        {
            if (logger?.IsEnabled(LogLevel.Information) == true)
                logger.LogInformation("Cache write error method={Method} invocationId={InvocationId}: {ErrorMessage}", method, invocationId, ex.Message);
        }
    }
}
