using System.ComponentModel.DataAnnotations;

namespace Application.Model.Observability;

/// <summary>按节点事件时间查找链路并按完整链路筛选</summary>
public sealed record TraceSearchRequest : IValidatableObject
{

    /// <summary>窗口起点（含）</summary>
    public DateTimeOffset StartTime { get; init; }


    /// <summary>窗口终点（不含）</summary>
    public DateTimeOffset EndTime { get; init; }


    /// <summary>节点所属服务</summary>
    [MaxLength(256)]
    public string? Service { get; init; }


    /// <summary>节点所属环境，留空时匹配全部环境</summary>
    [MaxLength(256)]
    public string? Environment { get; init; }


    /// <summary>节点运行的机器名或容器主机名</summary>
    [MaxLength(256)]
    public string? MachineName { get; init; }


    /// <summary>节点操作名关键词</summary>
    [MaxLength(256)]
    public string? Operation { get; init; }


    /// <summary>最短端到端耗时（毫秒）</summary>
    [Range(0, int.MaxValue)]
    public int MinDurationMs { get; init; }


    /// <summary>仅包含有错误节点的链路</summary>
    public bool ErrorsOnly { get; init; }


    /// <summary>按端到端耗时降序排列，默认按开始时间倒序</summary>
    public bool SlowestFirst { get; init; }


    /// <summary>页码</summary>
    [Range(1, 1000000)]
    public int Page { get; init; } = 1;


    /// <summary>每页链路数</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;


    /// <summary>限制单次事件查询跨度</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {

        if (StartTime == default || EndTime <= StartTime || EndTime - StartTime > TimeSpan.FromDays(7))
            yield return new ValidationResult("查询时间范围须大于零且不超过七天", [nameof(StartTime), nameof(EndTime)]);

    }

}