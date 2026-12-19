using Microsoft.EntityFrameworkCore;
using Repository.Core.Attributes;
using System.ComponentModel.DataAnnotations.Schema;

namespace Observability.Database.Persistence;

/// <summary>独立入库的链路节点，不要求父节点已到达</summary>
[PartitionTable(1, PartitionUnit.Day)]
[Index(nameof(TraceId), nameof(SpanId))]
[Index(nameof(ServiceName), nameof(StartTime))]
[Index(nameof(StartTime))]
public sealed class TelemetrySpan : TelemetryRecord
{

    /// <summary>链路标识的小写十六进制表示</summary>
    public required string TraceId { get; set; }


    /// <summary>节点标识</summary>
    public required string SpanId { get; set; }


    /// <summary>父节点标识，根节点为空</summary>
    public string? ParentSpanId { get; set; }


    /// <summary>操作名称</summary>
    public required string Name { get; set; }


    /// <summary>节点种类</summary>
    public int Kind { get; set; }


    /// <summary>操作开始时间</summary>
    public DateTimeOffset StartTime { get; set; }


    /// <summary>原始纳秒耗时</summary>
    public long Duration { get; set; }


    /// <summary>原始执行状态，未设置与成功不同</summary>
    public int StatusCode { get; set; }


    /// <summary>状态描述</summary>
    public string? StatusMessage { get; set; }


    /// <summary>传播状态</summary>
    public string TraceState { get; set; } = "";


    /// <summary>节点标志</summary>
    public long Flags { get; set; }


    /// <summary>事件及异常摘要</summary>
    [Column(TypeName = "jsonb")]
    public string Events { get; set; } = "[]";


    /// <summary>跨链路引用</summary>
    [Column(TypeName = "jsonb")]
    public string Links { get; set; } = "[]";

}