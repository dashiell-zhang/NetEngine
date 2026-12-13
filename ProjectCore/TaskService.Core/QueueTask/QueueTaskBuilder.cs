using System.Reflection;
using TaskService.Core.Models;

namespace TaskService.Core.QueueTask;
public class QueueTaskBuilder
{
    /// <summary>
    /// 队列任务默认租约时长
    /// </summary>
    public const int DefaultDuration = 5;

    public static readonly Dictionary<string, QueueTaskInfo> queueMethodList = [];


    /// <summary>
    /// 注册任务类自身声明的公开队列任务方法，校验任务名称、方法签名和并发数
    /// </summary>
    public static void Builder(Type cls)
    {

        TaskWorkerSelection.ValidateTaskType(cls);
        var taskList = cls.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => method.IsDefined(typeof(QueueTaskAttribute), inherit: false));

        foreach (var method in taskList)
        {

            var arguments = method.CustomAttributes.First(t => t.AttributeType == typeof(QueueTaskAttribute)).NamedArguments;
            var name = arguments.FirstOrDefault(t => t.MemberName == nameof(QueueTaskAttribute.Name)).TypedValue.Value as string;
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new InvalidOperationException($"队列任务方法 {TaskWorkerSelection.FormatMethod(method)} 必须指定非空且非纯空白的 Name");
            }

            TaskWorkerSelection.ValidateMethodSignature(method, "队列任务", name);

            int semaphore = (int?)arguments.FirstOrDefault(t => t.MemberName == nameof(QueueTaskAttribute.Semaphore)).TypedValue.Value ?? 1;

            if (semaphore <= 0)
            {
                throw new InvalidOperationException($"队列任务 {name} 的方法 {TaskWorkerSelection.FormatMethod(method)} 配置了 Semaphore = {semaphore}，并发数必须大于 0");
            }

            queueMethodList.Add(name, new()
            {
                Name = name,
                Semaphore = semaphore,
                DefaultSemaphore = semaphore,
                Method = method,
            });
        }

    }

}
