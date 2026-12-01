using Common;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WebAPI.Core.Libraries.HealthCheck;

/// <summary>
/// 通过写入短期探测键检查分布式缓存
/// </summary>
public class CacheHealthCheck(IDistributedCache distributedCache) : IHealthCheck
{

    /// <summary>
    /// 异步检测缓存写入并传递健康检查的取消令牌
    /// </summary>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {

        cancellationToken.ThrowIfCancellationRequested();
        var isHealthy = await distributedCache.SetAsync("cacheHealthCheck", "", TimeSpan.FromSeconds(10), cancellationToken: cancellationToken);

        return isHealthy
            ? HealthCheckResult.Healthy("A healthy result.")
            : new HealthCheckResult(context.Registration.FailureStatus, "An unhealthy result.");

    }

}
