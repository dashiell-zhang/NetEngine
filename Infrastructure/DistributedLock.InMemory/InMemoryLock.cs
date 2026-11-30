using DistributedLock.InMemory.Models;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace DistributedLock.InMemory;

/// <summary>
/// 基于进程内内存的锁实现
/// 不支持跨进程与跨机器互斥
/// </summary>
public sealed class InMemoryLock : IDistributedLock
{

    /// <summary>
    /// 超长等待分段设置定时器，避免超出单次等待时长限制
    /// </summary>
    private static readonly TimeSpan MaxWaitSegment = TimeSpan.FromDays(1);


    /// <summary>
    /// 以 key 为粒度的锁分组表
    /// </summary>
    private static readonly ConcurrentDictionary<string, LockGroup> Groups = new(StringComparer.Ordinal);


    /// <summary>
    /// 续期指定锁句柄
    /// </summary>
    /// <param name="lockHandle">锁句柄</param>
    /// <param name="expiry">新的失效时长</param>
    /// <param name="cancellationToken">取消续期等待的令牌</param>
    /// <returns>续期是否成功</returns>
    public Task<bool> RenewAsync(IDistributedLockHandle lockHandle, TimeSpan expiry, CancellationToken cancellationToken = default)
    {

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<bool>(cancellationToken);
        }

        if (expiry == default)
        {
            expiry = TimeSpan.FromMinutes(1);
        }

        if (expiry <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(expiry), "expiry 必须大于 0");
        }

        return Task.FromResult(lockHandle is InMemoryLockHandle inMemoryLockHandle && inMemoryLockHandle.Renew(expiry));

    }


    /// <summary>
    /// 等待并获取指定名称的锁
    /// </summary>
    /// <param name="key">锁名称</param>
    /// <param name="expiry">锁的失效时长与最长等待时长</param>
    /// <param name="semaphore">可同时持有锁的名额数量</param>
    /// <param name="cancellationToken">取消锁等待的令牌</param>
    /// <returns>成功获取的锁句柄</returns>
    public async Task<IDistributedLockHandle> LockAsync(string key, TimeSpan expiry = default, int semaphore = 1, CancellationToken cancellationToken = default)
    {

        var handle = await TryAcquireAsync(key, expiry, semaphore, wait: true, cancellationToken);
        return handle ?? throw new TimeoutException("获取锁" + key + "超时失败");

    }


    /// <summary>
    /// 尝试立即获取指定名称的锁
    /// </summary>
    /// <param name="key">锁名称</param>
    /// <param name="expiry">锁的失效时长</param>
    /// <param name="semaphore">可同时持有锁的名额数量</param>
    /// <param name="cancellationToken">取消锁获取的令牌</param>
    /// <returns>成功返回锁句柄 失败返回 null</returns>
    public Task<IDistributedLockHandle?> TryLockAsync(string key, TimeSpan expiry = default, int semaphore = 1, CancellationToken cancellationToken = default)
    {

        return TryAcquireAsync(key, expiry, semaphore, wait: false, cancellationToken);

    }


    /// <summary>
    /// 执行一次锁获取逻辑
    /// </summary>
    /// <param name="key">锁的名称</param>
    /// <param name="expiry">锁的失效时长</param>
    /// <param name="semaphore">可同时持有锁的名额数量</param>
    /// <param name="wait">是否等待直到超时</param>
    /// <param name="cancellationToken">取消锁等待的令牌</param>
    /// <returns>成功返回句柄 失败返回 null</returns>
    private static async Task<IDistributedLockHandle?> TryAcquireAsync(string key, TimeSpan expiry, int semaphore, bool wait, CancellationToken cancellationToken)
    {

        cancellationToken.ThrowIfCancellationRequested();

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

        var group = AcquireGroup(key);
        var groupReferenceTransferred = false;
        var startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (group.TryAcquireSlot(semaphore, wait, out var releaseNotification))
                {
                    try
                    {
                        var handle = new InMemoryLockHandle(key, group, expiry);
                        groupReferenceTransferred = true;
                        return handle;
                    }
                    catch
                    {
                        group.ReleaseSlot();
                        throw;
                    }
                }

                if (releaseNotification is null)
                {
                    return null;
                }

                var remaining = expiry - Stopwatch.GetElapsedTime(startTimestamp);
                if (remaining <= TimeSpan.Zero)
                {
                    return null;
                }

                try
                {
                    await releaseNotification.WaitAsync(remaining < MaxWaitSegment ? remaining : MaxWaitSegment, cancellationToken);
                }
                catch (TimeoutException)
                {
                    // 按总等待时间判断超时，长等待可以继续下一段
                }

                if (Stopwatch.GetElapsedTime(startTimestamp) >= expiry)
                {
                    return null;
                }
            }
        }
        finally
        {
            if (!groupReferenceTransferred)
            {
                ReleaseGroup(key, group);
            }
        }

    }


    /// <summary>
    /// 获取并保留指定名称的锁分组
    /// </summary>
    /// <param name="key">锁名称</param>
    /// <returns>已保留引用的锁分组</returns>
    private static LockGroup AcquireGroup(string key)
    {

        while (true)
        {
            var group = Groups.GetOrAdd(key, static _ => new LockGroup());

            lock (group.SyncRoot)
            {
                if (group.Removed)
                {
                    continue;
                }

                group.ReferenceCount++;
                return group;
            }
        }

    }


    /// <summary>
    /// 释放锁分组引用并在无人使用时移除分组
    /// </summary>
    /// <param name="key">锁名称</param>
    /// <param name="group">锁分组</param>
    internal static void ReleaseGroup(string key, LockGroup group)
    {

        lock (group.SyncRoot)
        {
            group.ReferenceCount--;

            if (group.ReferenceCount < 0)
            {
                throw new InvalidOperationException("锁分组引用计数不能小于 0");
            }

            if (group.ReferenceCount != 0)
            {
                return;
            }

            group.Removed = true;
            Groups.TryRemove(new KeyValuePair<string, LockGroup>(key, group));
        }

    }

}
