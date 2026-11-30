namespace DistributedLock.InMemory.Models
{
    /// <summary>
    /// 锁分组
    /// </summary>
    internal sealed class LockGroup
    {

        /// <summary>
        /// 保护分组生命周期、持有者计数和释放通知
        /// </summary>
        internal object SyncRoot { get; } = new();


        /// <summary>
        /// 当前占用此键名额的持有者总数
        /// </summary>
        private int holderCount;


        private TaskCompletionSource? releaseNotification;


        /// <summary>
        /// 按本次上限检查并占用名额，已满时按需订阅下一次释放通知
        /// </summary>
        internal bool TryAcquireSlot(int limit, bool wait, out Task? notification)
        {

            lock (SyncRoot)
            {
                notification = null;
                if (holderCount < limit)
                {
                    holderCount++;
                    return true;
                }

                if (wait)
                {
                    releaseNotification ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    notification = releaseNotification.Task;
                }
                return false;
            }

        }


        /// <summary>
        /// 归还名额并唤醒等待此分组的申请者重新竞争
        /// </summary>
        internal void ReleaseSlot()
        {

            lock (SyncRoot)
            {
                holderCount--;
                releaseNotification?.TrySetResult();
                releaseNotification = null;
            }

        }


        /// <summary>
        /// 正在获取或持有当前分组的引用数量
        /// </summary>
        internal int ReferenceCount;


        /// <summary>
        /// 当前分组是否已从分组表移除
        /// </summary>
        internal bool Removed;

    }
}
