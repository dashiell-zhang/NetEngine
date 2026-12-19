using Application.Model.Shared;

namespace Application.Model.Observability;

/// <summary>链路分页、窗口内的服务和环境及对应的机器名</summary>
public sealed record TraceSearchResponse(PageListDto<TraceSummary> Page, string[] Services, string[] Environments, string[] MachineNames);