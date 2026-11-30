using System.Reflection;
using System.Runtime.CompilerServices;

namespace TaskService.Core.QueueTask;
public class QueueTaskBuilder
{
    /// <summary>
    /// 队列任务默认租约时长
    /// </summary>
    public const int DefaultDuration = 5;

    public static readonly Dictionary<string, QueueTaskInfo> queueMethodList = [];


    /// <summary>
    /// 注册任务类自身声明的公开队列任务方法
    /// </summary>
    public static void Builder(Type cls)
    {

        TaskWorkerSelection.ValidateTaskType(cls);
        var taskList = cls.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => method.IsDefined(typeof(QueueTaskAttribute), inherit: false));

        foreach (var method in taskList)
        {

            bool isAsyncVoid = method.ReturnType == typeof(void) && method.GetCustomAttribute<AsyncStateMachineAttribute>() != null;

            if (isAsyncVoid)
            {
                throw new Exception($"{method.Name}返回类型暂不支持 async void 的返回类型方法，请调整为 async Task 或 async Task<>");
            }


            string name = method.CustomAttributes.Where(t => t.AttributeType == typeof(QueueTaskAttribute)).First().NamedArguments.Where(t => t.MemberName == "Name" && t.TypedValue.Value != null).Select(t => t.TypedValue.Value!.ToString()).First()!;

            int semaphore = 1;

            var semaphoreStr = method.CustomAttributes.Where(t => t.AttributeType == typeof(QueueTaskAttribute)).First().NamedArguments.Where(t => t.MemberName == "Semaphore" && t.TypedValue.Value != null).Select(t => t.TypedValue.Value!.ToString()).FirstOrDefault();

            if (semaphoreStr != null)
            {
                semaphore = int.Parse(semaphoreStr);
            }

            if (semaphore <= 0)
            {
                var parameters = string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.ToString()));
                throw new InvalidOperationException($"队列任务 {name} 的方法 {cls.FullName}.{method.Name}({parameters}) 配置了 Semaphore = {semaphore}，并发数必须大于 0");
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
