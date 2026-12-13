using System.Diagnostics;

namespace Observability.Core.Tracing;

/// <summary>
/// 隔离消息追踪监听器的异常，避免干扰入队、发布或消费结果
/// </summary>
public readonly struct MessagingActivity : IDisposable
{

    private readonly Activity? previous;


    /// <summary>
    /// 普通发布继承当前活动，指定消息来源时即使父节点缺失也不继承派发线程
    /// </summary>
    public MessagingActivity(ActivitySource source, string name, ActivityKind kind, ActivityContext? parent = null, IEnumerable<ActivityLink>? links = null)
    {

        previous = Activity.Current;
        if (parent.HasValue)
        {
            Activity.Current = null;
        }

        try
        {
            Activity = source.StartActivity(name, kind, parent.GetValueOrDefault(), links: links);
        }
        catch (Exception exception)
        {
            // 监听器可能在新活动成为当前节点后抛错
            Activity.Current = parent.HasValue ? null : previous;
            Debug.WriteLine($"消息追踪启动失败 {exception.GetType().Name}");
        }

    }


    /// <summary>
    /// 当前消息的追踪节点，未启用、未采样或监听器失败时可能为空
    /// </summary>
    public Activity? Activity { get; }


    /// <summary>
    /// 恢复调用方上下文，避免已成功提交的消息被报告为失败
    /// </summary>
    public void Dispose()
    {

        if (Activity is null && previous is null)
        {
            return;
        }

        try
        {
            Activity?.Dispose();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"消息追踪结束失败 {exception.GetType().Name}");
        }
        finally
        {
            Activity.Current = previous;
        }

    }

}
