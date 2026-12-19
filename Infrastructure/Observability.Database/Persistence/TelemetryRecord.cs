using System.ComponentModel.DataAnnotations.Schema;

namespace Observability.Database.Persistence;

/// <summary>三类追加记录共用的来源信息，不单独映射为表</summary>
public abstract class TelemetryRecord
{

    /// <summary>按接收时间分配的雪花主键</summary>
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public long Id { get; set; }


    /// <summary>服务名称</summary>
    public string? ServiceName { get; set; }


    /// <summary>服务实例标识</summary>
    public string? ServiceInstanceId { get; set; }


    /// <summary>部署环境</summary>
    public string? Environment { get; set; }


    /// <summary>资源及其模式地址</summary>
    [Column(TypeName = "jsonb")]
    public string Resource { get; set; } = "{}";


    /// <summary>采集范围及其模式地址</summary>
    [Column(TypeName = "jsonb")]
    public string Scope { get; set; } = "{}";


    /// <summary>保留 OTLP 值类型的动态属性</summary>
    [Column(TypeName = "jsonb")]
    public string Attributes { get; set; } = "[]";

}