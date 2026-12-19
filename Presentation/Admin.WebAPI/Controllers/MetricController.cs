using Application.Interface.Observability;
using Application.Model.Observability;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebAPI.Core.Filters;

namespace Admin.WebAPI.Controllers;

/// <summary>独立观测库性能监控</summary>
[SignVerifyFilter]
[Route("[controller]/[action]")]
[Authorize]
[ApiController]
public sealed class MetricController(IMetricQueryService metrics) : ControllerBase
{

    internal const string FunctionSign = "observability-metrics";


    /// <summary>按时间、服务、环境和机器查询请求、运行时、依赖及任务指标</summary>
    [HttpGet]
    public Task<MetricQueryResponse> Query([FromQuery] MetricQueryRequest request, CancellationToken cancellationToken) =>
        metrics.QueryAsync(request, cancellationToken);

}