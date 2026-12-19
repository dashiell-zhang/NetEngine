using System.ComponentModel.DataAnnotations;

namespace Application.Model.Observability;

/// <summary>按采样时间、服务、环境和机器查询性能指标</summary>
public sealed record MetricQueryRequest : IValidatableObject
{

    /// <summary>采样窗口起点（含）</summary>
    public DateTimeOffset StartTime { get; init; }


    /// <summary>采样窗口终点（不含）</summary>
    public DateTimeOffset EndTime { get; init; }


    /// <summary>精确匹配的服务名，留空时合并各服务</summary>
    [MaxLength(256)]
    public string? Service { get; init; }


    /// <summary>精确匹配的环境名，留空时合并各环境</summary>
    [MaxLength(256)]
    public string? Environment { get; init; }


    /// <summary>精确匹配机器名或容器主机名，留空时合并全部机器</summary>
    [MaxLength(256)]
    public string? MachineName { get; init; }


    /// <summary>限制聚合查询的时间跨度</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {

        if (StartTime == default || EndTime <= StartTime || EndTime - StartTime > TimeSpan.FromDays(7))
            yield return new ValidationResult("查询时间范围须大于零且不超过七天", [nameof(StartTime), nameof(EndTime)]);

    }

}