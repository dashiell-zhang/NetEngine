using Application.Interface.Observability;
using Application.Model.Observability;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;
using WebAPI.Core.Filters;

namespace Admin.WebAPI.Controllers;

/// <summary>独立观测库日志查询</summary>
[SignVerifyFilter]
[Route("[controller]/[action]")]
[Authorize]
[ApiController]
public sealed class ObservabilityLogController(ILogQueryService logs) : ControllerBase
{

    internal const string FunctionSign = "observability-logs";
    internal const string SearchRoute = "ObservabilityLog/Search";


    /// <summary>按请求体中的筛选条件查询观测日志和级别分布</summary>
    [HttpPost]
    public Task<LogSearchResponse> Search([FromBody] LogSearchRequest request, CancellationToken cancellationToken) =>
        logs.SearchAsync(request, cancellationToken);


    /// <summary>读取单条日志正文和结构化属性</summary>
    [HttpGet]
    [ProducesResponseType<LogDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LogDetail>> GetLog([Range(typeof(long), "1", "9223372036854775807")] long id, CancellationToken cancellationToken)
    {

        var detail = await logs.GetLogAsync(id, cancellationToken);
        return detail == null ? NotFound() : detail;

    }

}