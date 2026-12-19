using Application.Model.Observability;

namespace Application.Interface.Observability;

/// <summary>管理端链路追踪查询</summary>
public interface ITraceQueryService
{

    /// <summary>分页查询链路摘要及服务、环境和机器候选</summary>
    Task<TraceSearchResponse> SearchAsync(TraceSearchRequest request, CancellationToken cancellationToken);


    /// <summary>按链路标识查询节点，按授权附带日志</summary>
    Task<TraceDetail?> GetTraceAsync(string traceId, bool includeLogs, CancellationToken cancellationToken);


    /// <summary>查询指定链路内的单个节点详情</summary>
    Task<TraceSpanDetail?> GetSpanAsync(string traceId, string spanId, CancellationToken cancellationToken);

}