using DistributedLock.InMemory.Models;
using System.Diagnostics;

namespace DistributedLock.InMemory
{
    /// <summary>
    /// 内存锁句柄
    /// 释放时归还名额并触发分组清理
    /// </summary>
    internal sealed class InMemoryLockHandle : IDistributedLockHandle
    {

        /// <summary>
        /// 长租期过期检查的单次等待时长
        /// </summary>
        private static readonly TimeSpan ExpirationDelaySegment = TimeSpan.FromDays(1);

        /// <summary>
        /// 句柄状态同步对象
        /// </summary>
        private readonly object stateLock = new();


        /// <summary>
        /// 锁名称
        /// </summary>
        private readonly string key;

        /// <summary>
        /// 锁分组
        /// </summary>
        private readonly LockGroup group;

        /// <summary>
        /// 当前租约的过期释放控制器，空值表示句柄已释放
        /// </summary>
        private CancellationTokenSource? expiryCts;

        /// <summary>
        /// 本轮租约开始时的单调时钟读数
        /// </summary>
        private long leaseStartTimestamp;

        /// <summary>
        /// 本轮租约从起点起的有效时长
        /// </summary>
        private TimeSpan leaseDuration;


        /// <summary>
        /// 创建内存锁句柄并启动过期释放任务
        /// </summary>
        /// <param name="key">锁名称</param>
        /// <param name="group">锁分组</param>
        /// <param name="expiry">失效时长</param>
        internal InMemoryLockHandle(string key, LockGroup group, TimeSpan expiry)
        {

            ValidateExpiry(expiry);

            this.key = key;
            this.group = group;

            StartLease(Stopwatch.GetTimestamp(), expiry);

        }


        /// <summary>
        /// 释放锁
        /// </summary>
        public void Dispose()
        {

            CancellationTokenSource currentCts;

            lock (stateLock)
            {
                if (expiryCts is null)
                {
                    return;
                }

                currentCts = expiryCts;
                expiryCts = null;
            }

            currentCts.Cancel();
            currentCts.Dispose();
            ReleaseLock();

        }


        /// <summary>
        /// 异步释放锁并立即返回已经完成的等待结果
        /// </summary>
        public ValueTask DisposeAsync()
        {

            Dispose();
            return ValueTask.CompletedTask;

        }


        /// <summary>
        /// 续期有效租约，发现租约已到期时归还名额并通知等待者
        /// </summary>
        /// <param name="expiry">新的失效时长</param>
        /// <returns>续期是否成功</returns>
        internal bool Renew(TimeSpan expiry)
        {

            ValidateExpiry(expiry);

            CancellationTokenSource currentCts;
            bool expired;
            lock (stateLock)
            {
                if (expiryCts is null)
                {
                    return false;
                }

                var now = Stopwatch.GetTimestamp();
                expired = Stopwatch.GetElapsedTime(leaseStartTimestamp, now) >= leaseDuration;
                currentCts = expiryCts;
                if (expired)
                {
                    expiryCts = null;
                }
                else
                {
                    StartLease(now, expiry);
                }
            }

            currentCts.Cancel();
            currentCts.Dispose();
            if (expired)
            {
                ReleaseLock();
                return false;
            }

            return true;

        }


        /// <summary>
        /// 记录本轮租约并用相同的起点和时长安排到期释放
        /// </summary>
        private void StartLease(long startTimestamp, TimeSpan expiry)
        {

            leaseStartTimestamp = startTimestamp;
            leaseDuration = expiry;
            expiryCts = new CancellationTokenSource();
            _ = ExpireAsync(startTimestamp, expiry, expiryCts, expiryCts.Token);

        }


        /// <summary>
        /// 到期后自动释放
        /// </summary>
        /// <param name="startTimestamp">本轮租约起点</param>
        /// <param name="expiry">失效时长</param>
        /// <param name="expectedCts">当前过期释放控制器</param>
        /// <param name="cancellationToken">取消令牌</param>
        private async Task ExpireAsync(long startTimestamp, TimeSpan expiry, CancellationTokenSource expectedCts, CancellationToken cancellationToken)
        {

            try
            {
                while (true)
                {
                    var remaining = expiry - Stopwatch.GetElapsedTime(startTimestamp);
                    if (remaining <= TimeSpan.Zero)
                    {
                        break;
                    }

                    await Task.Delay(remaining > ExpirationDelaySegment ? ExpirationDelaySegment : remaining, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            lock (stateLock)
            {
                if (!ReferenceEquals(expiryCts, expectedCts))
                {
                    return;
                }

                expiryCts = null;
            }

            expectedCts.Dispose();
            ReleaseLock();

        }


        /// <summary>
        /// 归还信号量名额并释放锁分组引用
        /// </summary>
        private void ReleaseLock()
        {

            group.ReleaseSlot();
            InMemoryLock.ReleaseGroup(key, group);

        }


        /// <summary>
        /// 验证锁失效时长
        /// </summary>
        /// <param name="expiry">锁失效时长</param>
        private static void ValidateExpiry(TimeSpan expiry)
        {

            if (expiry <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(expiry), "expiry 必须大于 0");
            }

        }

    }
}
