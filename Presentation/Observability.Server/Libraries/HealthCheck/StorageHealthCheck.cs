using IdentifierGenerator;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Observability.Database.Persistence;
using Repository.Core.Partitioning;

namespace Observability.Server.Libraries.HealthCheck;

/// <summary>验证发号、观测表插入权限和当前分区，不写入探测记录</summary>
internal sealed class StorageHealthCheck(IServiceProvider services) : IHealthCheck
{

    /// <summary>在探测过程中解析依赖，租约或连接初始化失败时由健康检查框架报告未就绪</summary>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {

        cancellationToken.ThrowIfCancellationRequested();
        var id = services.GetRequiredService<IdService>().GetId();
        var maintenance = services.GetRequiredService<PartitionMaintenanceService<ObservabilityDatabaseContext>>();
        return await maintenance.CanWritePartitionsAsync(id, cancellationToken) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();

    }

}
