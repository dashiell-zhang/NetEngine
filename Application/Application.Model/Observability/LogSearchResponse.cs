using Application.Model.Shared;

namespace Application.Model.Observability;

/// <summary>日志分页、各级别匹配总数、窗口内的服务和环境及对应的机器名</summary>
public sealed record LogSearchResponse(PageListDto<LogSummary> Page, int[] LevelCounts, string[] Services, string[] Environments, string[] MachineNames);