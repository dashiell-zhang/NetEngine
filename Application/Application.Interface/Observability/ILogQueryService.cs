using Application.Model.Observability;

namespace Application.Interface.Observability;

/// <summary>只读查询独立观测库中的日志</summary>
public interface ILogQueryService
{

    /// <summary>按时间及筛选条件读取日志分页与级别分布</summary>
    Task<LogSearchResponse> SearchAsync(LogSearchRequest request, CancellationToken cancellationToken);


    /// <summary>按接收编号读取日志详情</summary>
    Task<LogDetail?> GetLogAsync(long id, CancellationToken cancellationToken);

}