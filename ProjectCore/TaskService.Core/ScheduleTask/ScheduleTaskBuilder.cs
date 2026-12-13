using global::QueueTask.Database.Models;
using Common;
using System.Reflection;
using System.Collections.Concurrent;
using TaskService.Core.Models;

namespace TaskService.Core.ScheduleTask;
/// <summary>
/// 维护选定任务模块的定时任务定义和可动态增加的运行实例
/// </summary>
public class ScheduleTaskBuilder
{

    /// <summary>
    /// 当前模块的运行实例，支持配置同步与调度并发访问
    /// </summary>
    public static readonly ConcurrentDictionary<string, ScheduleTaskInfo> scheduleMethodList = [];


    public static readonly Dictionary<string, ScheduleTaskInfo> argsScheduleMethodList = [];


    /// <summary>
    /// 校验任务名称和签名，从任务类自身声明的公开方法建立定时任务定义和已有带参实例
    /// </summary>
    public static void Builder(Type cls, List<TaskSetting> taskSettings)
    {

        TaskWorkerSelection.ValidateTaskType(cls);
        var taskList = cls.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);

        foreach (var method in taskList)
        {
            var attribute = method.GetCustomAttribute<ScheduleTaskAttribute>(inherit: false);
            if (attribute == null) continue;

            string name = attribute.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new InvalidOperationException($"定时任务方法 {TaskWorkerSelection.FormatMethod(method)} 必须指定非空且非纯空白的 Name");
            }

            TaskWorkerSelection.ValidateMethodSignature(method, "定时任务", name);

            string cron = attribute.Cron;
            bool skipIfRunning = attribute.SkipIfRunning;

            CronHelper.Validate(cron);
            var parameterType = method.GetParameters().FirstOrDefault()?.ParameterType;

            if (argsScheduleMethodList.TryGetValue(name, out var existing) ||
                (scheduleMethodList.TryGetValue(name, out existing) && existing.Method.GetParameters().Length == 0))
            {
                throw DuplicateName(name, existing.Method, method);
            }

            if (parameterType == null)
            {
                AddInstance(name, new ScheduleTaskInfo
                {
                    Name = name,
                    Cron = cron,
                    DefaultCron = cron,
                    Method = method,
                    SkipIfRunning = skipIfRunning
                });
            }
            else
            {

                argsScheduleMethodList.Add(name, new ScheduleTaskInfo
                {
                    Name = name,
                    Cron = cron,
                    DefaultCron = cron,
                    Method = method,
                    SkipIfRunning = skipIfRunning
                });

                var argsTaskList = taskSettings.Where(t => t.Name == name).ToList();

                foreach (var item in argsTaskList)
                {
                    string taskName = name + ":" + item.Id;

                    AddInstance(taskName, new ScheduleTaskInfo
                    {
                        Name = taskName,
                        TemplateName = name,
                        Cron = string.IsNullOrWhiteSpace(item.Cron) ? cron : item.Cron,
                        DefaultCron = cron,
                        Method = method,
                        Parameter = item.Parameter,
                        SkipIfRunning = skipIfRunning
                    });
                }

            }

        }

    }


    /// <summary>
    /// 初始化时拒绝重复名称，避免静默覆盖已发现的任务
    /// </summary>
    private static void AddInstance(string name, ScheduleTaskInfo info)
    {

        if (!scheduleMethodList.TryAdd(name, info))
        {
            throw DuplicateName(name, scheduleMethodList[name].Method, info.Method);
        }

    }


    /// <summary>
    /// 报告重名的定时任务及两个方法的声明类型和签名
    /// </summary>
    private static InvalidOperationException DuplicateName(string name, MethodInfo existing, MethodInfo incoming)
    {

        return new InvalidOperationException($"重复的定时任务名称 {name}，冲突方法为 {TaskWorkerSelection.FormatMethod(existing)} 和 {TaskWorkerSelection.FormatMethod(incoming)}");

    }

}

