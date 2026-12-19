using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Observability.Database.Models;
using Observability.Database.Persistence;
using Repository.Core.Partitioning;

namespace Observability.Database.Tasks;

/// <summary>仅在接收服务启动时及之后每小时检查观测分区</summary>
internal sealed class RetentionService(IServiceScopeFactory scopes, IOptions<RetentionOptions> settings, ILogger<RetentionService> logger) : BackgroundService
{

    /// <summary>分别清理三个信号，单表失败不阻断本轮其他清理</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {

        var options = settings.Value;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                await CleanAsync<TelemetryLog>(options.LogsDays, stoppingToken);
                await CleanAsync<TelemetrySpan>(options.TracesDays, stoppingToken);
                await CleanAsync<TelemetryMetric>(options.MetricsDays, stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

    }


    /// <summary>为每张表使用独立上下文，清理失败时记录实体名称并等待下轮重试</summary>
    private async Task CleanAsync<TEntity>(int retentionDays, CancellationToken stoppingToken) where TEntity : TelemetryRecord
    {

        stoppingToken.ThrowIfCancellationRequested();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var maintenance = scope.ServiceProvider.GetRequiredService<PartitionMaintenanceService<ObservabilityDatabaseContext>>();
            await maintenance.DropExpiredPartitionsAsync<TEntity>(retentionDays, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(exception, "清理过期观测分区失败，实体 {Entity}", typeof(TEntity).Name);
        }

    }

}