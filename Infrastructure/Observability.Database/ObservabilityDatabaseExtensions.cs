using Microsoft.Extensions.DependencyInjection;
using Observability.Database.Models;
using Observability.Database.Persistence;
using Observability.Database.Tasks;
using Observability.Database.Writers;
using Repository.Core.Extensions;
using Repository.Core.Partitioning;

namespace Observability.Database;

/// <summary>独立注册观测数据接收端或只读端</summary>
public static class ObservabilityDatabaseExtensions
{

    /// <summary>注册写入、自动建分区及保留策略，节点和维护锁由宿主提供</summary>
    public static IServiceCollection AddObservabilityStorage(this IServiceCollection services, string connectionString, Action<RetentionOptions> configure)
    {

        var snapshot = PartitionTableSnapshot.Load(connectionString);
        services.AddPostgreSqlContext<ObservabilityDatabaseContext>(connectionString, snapshot: snapshot, migrationHistoryTable: ObservabilityDatabaseContext.MigrationHistoryTable);
        services.AddPartitionMaintenance<ObservabilityDatabaseContext>("NetEngine.Observability");
        services.AddOptions<RetentionOptions>().Configure(configure)
            .Validate(options => options.LogsDays > 0 && options.TracesDays > 0 && options.MetricsDays > 0, "观测数据保留天数必须大于零")
            .ValidateOnStart();
        services.AddScoped<TelemetryWriter>();
        services.AddHostedService<RetentionService>();
        return services;

    }


    /// <summary>仅读取观测数据，不启动写入、分区维护或清理</summary>
    public static IServiceCollection AddObservabilityQuery(this IServiceCollection services, string connectionString, string? readConnectionString = null)
    {

        return services.AddPostgreSqlContext<ReadObservabilityDatabaseContext>(string.IsNullOrWhiteSpace(readConnectionString) ? connectionString : readConnectionString,
            readOnly: true, migrationHistoryTable: ObservabilityDatabaseContext.MigrationHistoryTable);

    }

}