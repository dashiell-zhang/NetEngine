using Application.Model.Observability;

namespace Application.Interface.Observability;

/// <summary>独立观测库的性能监控查询</summary>
public interface IMetricQueryService
{

    /// <summary>按采样窗口合并实例的指标增量与直方图</summary>
    Task<MetricQueryResponse> QueryAsync(MetricQueryRequest request, CancellationToken cancellationToken);

}