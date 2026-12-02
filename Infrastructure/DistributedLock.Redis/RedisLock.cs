using DistributedLock.Redis.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace DistributedLock.Redis;

/// <summary>
/// 基于 Redis 的分布式锁实现
/// </summary>
public class RedisLock : IDistributedLock, IAsyncDisposable, IDisposable
{

    /// <summary>
    /// 按 Redis 时间清理过期租约，申请时检查总数，续期时检查所有权
    /// </summary>
    private const string UpdateLeaseScript = """
        local key = KEYS[1]
        local owner = ARGV[1]
        local time = redis.call('TIME')
        local now = time[1] * 1000 + math.floor(time[2] / 1000)
        redis.call('ZREMRANGEBYSCORE', key, '-inf', now)

        if ARGV[3] then
            if redis.call('ZCARD', key) >= tonumber(ARGV[3]) then return 0 end
        elseif not redis.call('ZSCORE', key, owner) then
            return 0
        end

        redis.call('ZADD', key, now + tonumber(ARGV[2]), owner)
        local latest = redis.call('ZREVRANGE', key, 0, 0, 'WITHSCORES')
        redis.call('PEXPIREAT', key, latest[2])
        return 1
        """;


    /// <summary>
    /// 保护共享建连任务与释放状态
    /// </summary>
    private readonly object connectionLock = new();

    private Task<ConnectionMultiplexer>? connectionTask;


    /// <summary>
    /// Redis 锁配置
    /// </summary>
    private readonly RedisSetting redisSetting;


    /// <summary>
    /// Redis 锁日志记录器
    /// </summary>
    private readonly ILogger<RedisLock> logger;

    private bool disposed;


    /// <summary>
    /// 创建 Redis 分布式锁实例
    /// </summary>
    /// <param name="config">当前实例固定的 Redis 配置</param>
    /// <param name="logger">Redis 锁日志记录器</param>
    public RedisLock(RedisSetting config, ILogger<RedisLock>? logger = null)
    {

        ArgumentException.ThrowIfNullOrWhiteSpace(config.Configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(config.InstanceName);
        redisSetting = new RedisSetting { Configuration = config.Configuration, InstanceName = config.InstanceName };
        this.logger = logger ?? NullLogger<RedisLock>.Instance;

    }


    /// <summary>
    /// 续期当前句柄仍然持有的 Redis 锁
    /// </summary>
    /// <param name="lockHandle">锁句柄</param>
    /// <param name="expiry">新的失效时长</param>
    /// <param name="cancellationToken">取消续期等待的令牌</param>
    /// <returns>是否续期成功</returns>
    public async Task<bool> RenewAsync(IDistributedLockHandle lockHandle, TimeSpan expiry, CancellationToken cancellationToken = default)
    {

        cancellationToken.ThrowIfCancellationRequested();

        if (lockHandle is not RedisLockHandle redisLockHandle || redisLockHandle.IsDisposed)
        {
            return false;
        }

        if (expiry == default)
        {
            expiry = TimeSpan.FromMinutes(1);
        }

        try
        {
            var renewalTask = UpdateLeaseAsync(redisLockHandle.Database, redisLockHandle.LockKey, redisLockHandle.LockValue, expiry, null);

            try
            {
                return await renewalTask.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _ = ObserveCompletionAsync(renewalTask);
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }

    }


    /// <summary>
    /// 观察无法由 StackExchange.Redis 取消的底层续期任务
    /// </summary>
    /// <param name="task">已经提交到底层连接的续期任务</param>
    private static async Task ObserveCompletionAsync(Task task)
    {

        try
        {
            await task;
        }
        catch
        {
        }

    }


    /// <summary>
    /// 立即尝试获取指定名称的 Redis 锁，竞争失败时在等待期限内重试
    /// </summary>
    /// <param name="key">锁名称</param>
    /// <param name="expiry">失效时长和最长等待时长</param>
    /// <param name="semaphore">允许同时持有锁的名额数量</param>
    /// <param name="cancellationToken">取消锁等待的令牌</param>
    /// <returns>成功获取的锁句柄</returns>
    public async Task<IDistributedLockHandle> LockAsync(string key, TimeSpan expiry = default, int semaphore = 1, CancellationToken cancellationToken = default)
    {

        expiry = ValidateAcquireArguments(key, expiry, semaphore);
        cancellationToken.ThrowIfCancellationRequested();

        var startTimestamp = Stopwatch.GetTimestamp();

        var keyMd5 = redisSetting.InstanceName + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(key)));
        var database = (await WaitForConnectionAsync(cancellationToken)).GetDatabase();

        do
        {
            var handle = await TryTakeAsync(database, keyMd5, expiry, semaphore, cancellationToken);
            if (handle is not null)
            {
                return handle;
            }

            var remaining = expiry - Stopwatch.GetElapsedTime(startTimestamp);
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var retryDelay = remaining < TimeSpan.FromMilliseconds(100) ? remaining : TimeSpan.FromMilliseconds(100);
            await Task.Delay(retryDelay, cancellationToken);
        }
        while (Stopwatch.GetElapsedTime(startTimestamp) < expiry);

        cancellationToken.ThrowIfCancellationRequested();
        throw new TimeoutException("获取锁" + key + "超时失败");

    }


    /// <summary>
    /// 尝试立即获取指定名称的 Redis 锁
    /// </summary>
    /// <param name="key">锁名称</param>
    /// <param name="expiry">失效时长</param>
    /// <param name="semaphore">允许同时持有锁的名额数量</param>
    /// <param name="cancellationToken">取消锁获取的令牌</param>
    /// <returns>成功返回锁句柄，失败返回 null</returns>
    public async Task<IDistributedLockHandle?> TryLockAsync(string key, TimeSpan expiry = default, int semaphore = 1, CancellationToken cancellationToken = default)
    {

        expiry = ValidateAcquireArguments(key, expiry, semaphore);
        cancellationToken.ThrowIfCancellationRequested();

        var keyMd5 = redisSetting.InstanceName + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(key)));
        var database = (await WaitForConnectionAsync(cancellationToken)).GetDatabase();

        return await TryTakeAsync(database, keyMd5, expiry, semaphore, cancellationToken);

    }


    /// <summary>
    /// 等待 Redis 连接并响应调用方取消
    /// </summary>
    /// <param name="cancellationToken">取消连接等待的令牌</param>
    /// <returns>可复用的 Redis 连接</returns>
    private async Task<ConnectionMultiplexer> WaitForConnectionAsync(CancellationToken cancellationToken)
    {

        Task<ConnectionMultiplexer> attempt;
        lock (connectionLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (connectionTask is null || connectionTask.IsFaulted || connectionTask.IsCanceled)
            {
                connectionTask = ConnectionMultiplexer.ConnectAsync(redisSetting.Configuration);
            }
            attempt = connectionTask;
        }

        try
        {
            return await attempt.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = ObserveCompletionAsync(attempt);
            throw;
        }

    }


    /// <summary>
    /// 尝试获取 Redis 锁并在取消竞争时清理可能已经获取的锁
    /// </summary>
    /// <param name="database">Redis 数据库</param>
    /// <param name="lockKey">锁键</param>
    /// <param name="expiry">锁租约时长</param>
    /// <param name="semaphore">本次申请使用的并发上限</param>
    /// <param name="cancellationToken">取消锁获取的令牌</param>
    /// <returns>本次取得的租约句柄或空值</returns>
    private async Task<RedisLockHandle?> TryTakeAsync(IDatabase database, string lockKey, TimeSpan expiry, int semaphore, CancellationToken cancellationToken)
    {

        cancellationToken.ThrowIfCancellationRequested();
        var lockValue = CreateLockValue();
        var takeTask = UpdateLeaseAsync(database, lockKey, lockValue, expiry, semaphore);

        try
        {
            return await takeTask.WaitAsync(cancellationToken) ? new RedisLockHandle(database, lockKey, lockValue, logger) : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = ReleaseCanceledTakeAsync(takeTask, database, lockKey, lockValue);
            throw;
        }

    }


    /// <summary>
    /// 原子写入持有者的到期时间，传入上限时申请新租约，省略时仅续期已有租约
    /// </summary>
    private static async Task<bool> UpdateLeaseAsync(IDatabase database, string lockKey, string lockValue, TimeSpan expiry, int? semaphore)
    {

        if (expiry <= TimeSpan.Zero)
            return false;

        var milliseconds = (long)Math.Ceiling(expiry.TotalMilliseconds);
        RedisValue[] arguments = semaphore is int limit ? [lockValue, milliseconds, limit] : [lockValue, milliseconds];
        return (long)await database.ScriptEvaluateAsync(UpdateLeaseScript, [lockKey], arguments) == 1;

    }


    /// <summary>
    /// 清理调用方取消后底层命令可能已经获取的 Redis 锁
    /// </summary>
    /// <param name="takeTask">无法由 StackExchange.Redis 取消的获取任务</param>
    /// <param name="database">Redis 数据库</param>
    /// <param name="lockKey">锁键</param>
    /// <param name="lockValue">锁所有权值</param>
    private async Task ReleaseCanceledTakeAsync(Task<bool> takeTask, IDatabase database, string lockKey, string lockValue)
    {

        try
        {
            if (await takeTask)
            {
                await database.SortedSetRemoveAsync(lockKey, lockValue);
            }
        }
        catch (Exception ex)
        {
            LogCanceledTakeErrorSafely(ex, lockKey);
        }

    }


    /// <summary>
    /// 记录取消后清理 Redis 锁的异常且防止日志提供程序异常逃逸到锁生命周期
    /// </summary>
    /// <param name="exception">需要记录的异常</param>
    /// <param name="lockKey">需要清理的 Redis 锁键</param>
    private void LogCanceledTakeErrorSafely(Exception exception, string lockKey)
    {

        try
        {
            logger.LogError(exception, "Cleanup canceled Redis distributed lock acquisition failed for key {LockKey}", lockKey);
        }
        catch
        {
        }

    }


    /// <summary>
    /// 验证并规范化锁获取参数
    /// </summary>
    /// <param name="key">锁名称</param>
    /// <param name="expiry">锁失效时长</param>
    /// <param name="semaphore">允许同时持有锁的名额数量</param>
    /// <returns>规范化后的锁失效时长</returns>
    private static TimeSpan ValidateAcquireArguments(string key, TimeSpan expiry, int semaphore)
    {

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("key 不能为空", nameof(key));
        }

        if (semaphore <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(semaphore), "semaphore 必须大于 0");
        }

        if (expiry == default)
        {
            expiry = TimeSpan.FromMinutes(1);
        }

        if (expiry <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(expiry), "expiry 必须大于 0");
        }

        return expiry;

    }


    /// <summary>
    /// 释放已创建的 Redis 连接
    /// </summary>
    public void Dispose()
    {

        DisposeAsync().AsTask().GetAwaiter().GetResult();

    }


    /// <summary>
    /// 异步释放当前实例拥有的连接
    /// </summary>
    public async ValueTask DisposeAsync()
    {

        Task<ConnectionMultiplexer>? attempt;
        lock (connectionLock)
        {
            if (disposed) return;
            disposed = true;
            attempt = connectionTask;
        }

        if (attempt is null) return;
        ConnectionMultiplexer connection;
        try
        {
            connection = await attempt.ConfigureAwait(false);
        }
        catch
        {
            // 连接建立失败时不存在需要释放的实例
            return;
        }
        await connection.DisposeAsync().ConfigureAwait(false);

    }


    /// <summary>
    /// 创建当前锁持有者的唯一所有权令牌
    /// </summary>
    private static string CreateLockValue()
    {

        return Guid.CreateVersion7().ToString("N");

    }

}
