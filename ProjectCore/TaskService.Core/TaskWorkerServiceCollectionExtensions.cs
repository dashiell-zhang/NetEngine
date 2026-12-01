using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using global::QueueTask.Database;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaskService.Core.QueueTask;
using TaskService.Core.ScheduleTask;

namespace TaskService.Core;

/// <summary>
/// 显式选择 Worker 的业务库和任务类型，使用宿主默认并发锁
/// </summary>
public static class TaskWorkerServiceCollectionExtensions
{

    /// <summary>
    /// 注册单个业务库的执行器，不扫描其他已加载模块
    /// </summary>
    public static IServiceCollection AddTaskWorker<TContext>(this IServiceCollection services, IEnumerable<Type> taskTypes) where TContext : DbContext
    {

        if (services.Any(descriptor => descriptor.ServiceType == typeof(TaskWorkerSelection)))
        {
            throw new InvalidOperationException("一个任务宿主只能选择一个执行数据库");
        }

        var types = taskTypes.Distinct().ToArray();
        foreach (var type in types)
        {
            TaskWorkerSelection.ValidateTaskType(type);
        }

        services.AddSingleton(new TaskWorkerSelection(types));
        services.AddQueueTaskDatabase<TContext>();
        services.AddSingleton<IQueueTaskStore>(provider => provider.GetRequiredService<QueueTaskStore<TContext>>());
        services.AddScoped<IQueueTaskProducer>(provider => provider.GetRequiredService<QueueTaskProducer<TContext>>());
        services.AddScoped<QueueTaskService>();
        foreach (var type in types)
        {
            services.AddScoped(type);
        }

        services.AddHostedService<InitTaskBackgroundService>();
#if !DEBUG
        services.AddSingleton<TaskSettingChangeListener>();
        services.AddHostedService<TaskSettingSyncBackgroundService>();
#endif
        services.AddHostedService<QueueTaskBackgroundService>();
        services.AddHostedService<ScheduleTaskBackgroundService>();
        return services;

    }


    /// <summary>
    /// 等待选定任务模块初始化，供宿主 Debug 交互使用
    /// </summary>
    public static Task WaitForTaskInitializationAsync(this IServiceProvider services, CancellationToken cancellationToken)
    {

        return services.GetServices<IHostedService>().OfType<InitTaskBackgroundService>().Single().WaitForInitializationAsync(cancellationToken);

    }

}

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
