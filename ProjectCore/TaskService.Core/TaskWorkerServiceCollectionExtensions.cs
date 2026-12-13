using global::QueueTask.Database;
using global::QueueTask.Database.Tracing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TaskService.Core.Models;
using TaskService.Core.QueueTask;
using TaskService.Core.ScheduleTask;
using TaskService.Core.Tasks;

namespace TaskService.Core;

/// <summary>
/// 显式选择 Worker 的业务库和任务类型，使用宿主默认并发锁
/// </summary>
public static class TaskWorkerServiceCollectionExtensions
{

    /// <summary>
    /// 注册单个业务库的执行器，不扫描其他已加载模块
    /// </summary>
    public static IServiceCollection AddTaskWorker<TContext>(this IServiceCollection services, IEnumerable<Type> taskTypes, bool traceScheduleTasks = false, bool measureQueueTasks = false, bool measureScheduleTasks = false) where TContext : DbContext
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

        services.AddQueueTaskDatabase<TContext>();
        services.AddSingleton(provider => new TaskWorkerSelection(types)
        {
            TraceQueueTasks = provider.GetRequiredService<QueueTaskTracing<TContext>>().Enabled,
            TraceScheduleTasks = traceScheduleTasks,
            MeasureQueueTasks = measureQueueTasks,
            MeasureScheduleTasks = measureScheduleTasks
        });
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
