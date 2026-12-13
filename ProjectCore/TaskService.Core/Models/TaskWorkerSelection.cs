using System.Reflection;
using System.Runtime.CompilerServices;

namespace TaskService.Core.Models;

/// <summary>
/// 保存本任务宿主显式选择的任务类型
/// </summary>
internal sealed class TaskWorkerSelection(IReadOnlyList<Type> taskTypes)
{

    /// <summary>
    /// 允许发现和同步配置的任务类型
    /// </summary>
    public IReadOnlyList<Type> TaskTypes { get; } = taskTypes;


    /// <summary>
    /// 本模块的队列任务是否启用追踪
    /// </summary>
    public bool TraceQueueTasks { get; init; }


    /// <summary>
    /// 是否为实际执行的定时任务创建追踪节点
    /// </summary>
    public bool TraceScheduleTasks { get; init; }


    /// <summary>
    /// 是否记录队列任务执行指标
    /// </summary>
    public bool MeasureQueueTasks { get; init; }


    /// <summary>
    /// 是否记录定时任务执行指标
    /// </summary>
    public bool MeasureScheduleTasks { get; init; }


    /// <summary>
    /// 校验任务类公开、非抽象且直接继承 TaskBase
    /// </summary>
    internal static void ValidateTaskType(Type taskType)
    {

        ArgumentNullException.ThrowIfNull(taskType);
        if (!taskType.IsPublic || taskType.IsAbstract || taskType.BaseType != typeof(TaskBase))
        {
            throw new ArgumentException($"任务类型 {taskType.FullName} 必须是直接继承 TaskBase 的公开非抽象类", nameof(taskType));
        }

    }


    /// <summary>
    /// 校验任务方法的返回类型和执行器可传入的参数数量
    /// </summary>
    internal static void ValidateMethodSignature(MethodInfo method, string taskKind, string taskName)
    {

        var returnType = method.ReturnType;
        bool isSyncVoid = returnType == typeof(void) && !method.IsDefined(typeof(AsyncStateMachineAttribute), inherit: false);
        bool isTask = returnType == typeof(Task) || (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>));
        if (!isSyncVoid && !isTask)
        {
            var actualReturnType = returnType == typeof(void) ? "async void (System.Void)" : returnType.ToString();
            throw new InvalidOperationException($"{taskKind} {taskName} 的方法 {FormatMethod(method)} 的实际返回类型为 {actualReturnType}，只允许同步 void、Task 或 Task<T>");
        }

        var parameterCount = method.GetParameters().Length;
        if (parameterCount > 1)
        {
            throw new InvalidOperationException($"{taskKind} {taskName} 的方法 {FormatMethod(method)} 声明了 {parameterCount} 个参数，任务方法最多允许一个参数");
        }

    }


    /// <summary>
    /// 用声明类型、方法名和参数类型区分不同任务类及重载
    /// </summary>
    internal static string FormatMethod(MethodInfo method)
    {

        var parameters = string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.ToString()));
        return $"{method.DeclaringType}.{method.Name}({parameters})";

    }

}
