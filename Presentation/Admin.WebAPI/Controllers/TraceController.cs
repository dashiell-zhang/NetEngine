using Application.Interface;
using Application.Interface.Observability;
using Application.Model.Observability;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;
using WebAPI.Core.Extensions;
using WebAPI.Core.Filters;

namespace Admin.WebAPI.Controllers;

/// <summary>链路追踪</summary>
[SignVerifyFilter]
[Route("[controller]/[action]")]
[Authorize]
[ApiController]
public sealed class TraceController(ITraceQueryService traces, IAuthorizeService authorization) : ControllerBase
{

    internal const string FunctionSign = "traces";
    private const string TraceIdPattern = "^[0-9a-fA-F]{32}$";


    /// <summary>按请求体中的筛选条件查询链路列表及服务、环境和机器候选</summary>
    [HttpPost]
    public Task<TraceSearchResponse> Search([FromBody] TraceSearchRequest request, CancellationToken cancellationToken) =>
        traces.SearchAsync(request, cancellationToken);


    /// <summary>查询链路节点，仅在具有日志查询权限时附带关联日志</summary>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<TraceDetail>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TraceDetail>> GetTrace([Required, RegularExpression(TraceIdPattern)] string traceId, CancellationToken cancellationToken)
    {

        var includeLogs = await authorization.CheckFunctionAuthorizeAsync(User.GetUserId(), typeof(Program).Assembly.GetName().Name!, ObservabilityLogController.SearchRoute, ObservabilityLogController.FunctionSign);
        var detail = await traces.GetTraceAsync(traceId, includeLogs, cancellationToken);
        return detail == null ? NotFound() : detail;

    }


    /// <summary>查询链路节点详情</summary>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<TraceSpanDetail>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TraceSpanDetail>> GetSpan([Required, RegularExpression(TraceIdPattern)] string traceId, [Required, RegularExpression("^[0-9a-fA-F]{16}$")] string spanId, CancellationToken cancellationToken)
    {

        var detail = await traces.GetSpanAsync(traceId, spanId, cancellationToken);
        return detail == null ? NotFound() : detail;

    }

}