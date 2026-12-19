using System.ComponentModel.DataAnnotations;

namespace Application.Model.Observability;

/// <summary>在指定时间窗口内组合筛选观测日志</summary>
public sealed record LogSearchRequest : IValidatableObject
{

    /// <summary>窗口起点（含）</summary>
    public DateTimeOffset StartTime { get; init; }


    /// <summary>窗口终点（不含）</summary>
    public DateTimeOffset EndTime { get; init; }


    /// <summary>服务名称</summary>
    [MaxLength(256)]
    public string? Service { get; init; }


    /// <summary>部署环境</summary>
    [MaxLength(256)]
    public string? Environment { get; init; }


    /// <summary>产生日志的机器名或容器主机名</summary>
    [MaxLength(256)]
    public string? MachineName { get; init; }


    /// <summary>OTLP 严重级别分组，零为未指定，1 至 6 为 Trace 至 Fatal</summary>
    [Range(0, 6)]
    public int? Level { get; init; }


    /// <summary>正文或事件名中的关键词</summary>
    [MaxLength(256)]
    public string? Keyword { get; init; }


    /// <summary>链路标识</summary>
    [RegularExpression("^[0-9a-fA-F]{32}$")]
    public string? TraceId { get; init; }


    /// <summary>节点标识</summary>
    [RegularExpression("^[0-9a-fA-F]{16}$")]
    public string? SpanId { get; init; }


    /// <summary>页码</summary>
    [Range(1, 1000000)]
    public int Page { get; init; } = 1;


    /// <summary>每页记录数</summary>
    [Range(1, 100)]
    public int PageSize { get; init; } = 20;


    /// <summary>限制一次查询的事件时间范围</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {

        if (StartTime == default || EndTime <= StartTime || EndTime - StartTime > TimeSpan.FromDays(7))
            yield return new ValidationResult("查询时间范围须大于零且不超过七天", [nameof(StartTime), nameof(EndTime)]);

    }

}