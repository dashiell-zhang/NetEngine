using Common;
using System.Reflection;

namespace TaskService.Core.ScheduleTask;

/// <summary>
/// 周期性定时任务信息模型
/// </summary>
public class ScheduleTaskInfo
{

    // 仅由调度循环记录已经结束的表达式
    private string? exhaustedCron;


    /// <summary>
    /// 任务名称
    /// </summary>
    public string Name { get; set; }


    /// <summary>
    /// 带参实例的原始声明名，观察执行情况时不包含配置编号
    /// </summary>
    internal string? TemplateName { get; init; }


    /// <summary>
    /// 参数
    /// </summary>
    public string? Parameter { get; set; }


    /// <summary>
    /// Cron 表达式
    /// </summary>
    public string Cron { get; set; }


    /// <summary>
    /// 声明时的 Cron，清空数据库覆盖配置时恢复使用
    /// </summary>
    internal string DefaultCron { get; init; } = "";


    /// <summary>
    /// 方法
    /// </summary>
    public MethodInfo Method { get; set; }


    /// <summary>
    /// 计算下一个 Cron 触发点的时间基准
    /// </summary>
    public DateTimeOffset? LastTime { get; set; }


    /// <summary>
    /// 是否启用
    /// </summary>
    public bool IsEnable { get; set; }


    /// <summary>
    /// 上次执行未完成时跳过本次触发
    /// </summary>
    public bool SkipIfRunning { get; set; }


    /// <summary>
    /// 计算下一次触发时间，已结束的表达式只在 Cron 改变后从当前时间重新计算
    /// </summary>
    internal DateTimeOffset? GetNextOccurrence(DateTimeOffset now)
    {

        var cron = Cron;
        if (exhaustedCron != null)
        {
            if (cron == exhaustedCron)
            {
                return null;
            }

            LastTime = now;
            exhaustedCron = null;
        }

        LastTime ??= now;
        var nextTime = CronHelper.GetNextOccurrence(cron, LastTime.Value);
        if (nextTime == null)
        {
            exhaustedCron = cron;
        }
        return nextTime;

    }

}
