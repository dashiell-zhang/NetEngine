using Microsoft.EntityFrameworkCore;
using Repository.Core.Attributes;
using System.ComponentModel.DataAnnotations.Schema;

namespace Observability.Database.Persistence;

/// <summary>按资源、范围和属性区分的单个指标采样点</summary>
[PartitionTable(1, PartitionUnit.Day)]
[Index(nameof(ServiceName), nameof(Name), nameof(Timestamp))]
[Index(nameof(Timestamp))]
public sealed class TelemetryMetric : TelemetryRecord
{

    /// <summary>采样时间</summary>
    public DateTimeOffset Timestamp { get; set; }


    /// <summary>聚合起始时间</summary>
    public DateTimeOffset? StartTime { get; set; }


    /// <summary>指标名称</summary>
    public required string Name { get; set; }


    /// <summary>指标描述</summary>
    public string Description { get; set; } = "";


    /// <summary>计量单位</summary>
    public string Unit { get; set; } = "";


    /// <summary>指标类型</summary>
    public required string Type { get; set; }


    /// <summary>增量或累计聚合类型</summary>
    public int? Temporality { get; set; }


    /// <summary>求和指标是否单调递增</summary>
    public bool? IsMonotonic { get; set; }


    /// <summary>数据点标志，包括无记录标记</summary>
    public long Flags { get; set; }


    /// <summary>整数采样值</summary>
    public long? IntValue { get; set; }


    /// <summary>浮点采样值</summary>
    public double? DoubleValue { get; set; }


    /// <summary>显式桶直方图及统计值</summary>
    [Column(TypeName = "jsonb")]
    public string? Histogram { get; set; }

}