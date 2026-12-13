using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QueueTask.Database.Tracing;

namespace QueueTask.Database;

/// <summary>
/// 按具体业务上下文接入本地队列能力
/// </summary>
public static class QueueTaskServiceCollectionExtensions
{

    /// <summary>
    /// 注册模块入队能力，不启动任务执行器或选择全局默认业务库
    /// </summary>
    public static IServiceCollection AddQueueTaskDatabase<TContext>(this IServiceCollection services, bool tracing = false, bool propagateContext = true) where TContext : DbContext
    {

        // Worker 也会注册本库能力，沿用宿主先前选定的追踪策略
        if (services.Any(descriptor => descriptor.ServiceType == typeof(QueueTaskTracing<TContext>)))
        {
            return services;
        }

        services.AddSingleton(_ => new QueueTaskTracing<TContext>(tracing, propagateContext));
        if (tracing && propagateContext)
        {
            services.ConfigureDbContext<TContext>((provider, builder) => builder.AddInterceptors(provider.GetRequiredService<QueueTaskTracing<TContext>>().Interceptor!), ServiceLifetime.Singleton);
        }

        services.TryAddScoped<QueueTaskProducer<TContext>>();
        services.TryAddSingleton<QueueTaskStore<TContext>>();
        services.TryAddSingleton<QueueTaskManagement<TContext>>();
        return services;

    }

}
