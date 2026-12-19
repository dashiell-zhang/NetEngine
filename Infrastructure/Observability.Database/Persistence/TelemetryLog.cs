using Microsoft.EntityFrameworkCore;
using Repository.Core.Attributes;

namespace Observability.Database.Persistence;

/// <summary>日志记录，可独立于链路存在</summary>
[PartitionTable(1, PartitionUnit.Day)]
[Index(nameof(TraceId), nameof(SpanId))]
[Index(nameof(ServiceName), nameof(Timestamp))]
[Index(nameof(Timestamp))]
public sealed class TelemetryLog : TelemetryRecord
{

    /// <summary>事件发生时间，未上报时为空</summary>
    public DateTimeOffset? Timestamp { get; set; }


    /// <summary>采集端观察时间</summary>
    public DateTimeOffset? ObservedTimestamp { get; set; }


    /// <summary>链路标识</summary>
    public string? TraceId { get; set; }


    /// <summary>节点标识</summary>
    public string? SpanId { get; set; }


    /// <summary>标准严重级别</summary>
    public int SeverityNumber { get; set; }


    /// <summary>来源级别名称</summary>
    public string SeverityText { get; set; } = "";


    /// <summary>正文类型，区分普通文本和结构化数据</summary>
    public string? BodyType { get; set; }


    /// <summary>文本原文或非文本值的 Protobuf JSON</summary>
    public string? Body { get; set; }


    /// <summary>事件名称</summary>
    public string EventName { get; set; } = "";


    /// <summary>关联链路标志</summary>
    public long Flags { get; set; }

}