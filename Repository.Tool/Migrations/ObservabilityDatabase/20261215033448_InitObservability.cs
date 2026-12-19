using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Repository.Tool.Migrations.ObservabilityDatabase;

/// <inheritdoc />
public partial class _20261215033448_InitObservability : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TelemetryLog",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false, comment: "按接收时间分配的雪花主键"),
                Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true, comment: "事件发生时间，未上报时为空"),
                ObservedTimestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true, comment: "采集端观察时间"),
                TraceId = table.Column<string>(type: "text", nullable: true, comment: "链路标识"),
                SpanId = table.Column<string>(type: "text", nullable: true, comment: "节点标识"),
                SeverityNumber = table.Column<int>(type: "integer", nullable: false, comment: "标准严重级别"),
                SeverityText = table.Column<string>(type: "text", nullable: false, comment: "来源级别名称"),
                BodyType = table.Column<string>(type: "text", nullable: true, comment: "正文类型，区分普通文本和结构化数据"),
                Body = table.Column<string>(type: "text", nullable: true, comment: "文本原文或非文本值的 Protobuf JSON"),
                EventName = table.Column<string>(type: "text", nullable: false, comment: "事件名称"),
                Flags = table.Column<long>(type: "bigint", nullable: false, comment: "关联链路标志"),
                ServiceName = table.Column<string>(type: "text", nullable: true, comment: "服务名称"),
                ServiceInstanceId = table.Column<string>(type: "text", nullable: true, comment: "服务实例标识"),
                Environment = table.Column<string>(type: "text", nullable: true, comment: "部署环境"),
                Resource = table.Column<string>(type: "jsonb", nullable: false, comment: "资源及其模式地址"),
                Scope = table.Column<string>(type: "jsonb", nullable: false, comment: "采集范围及其模式地址"),
                Attributes = table.Column<string>(type: "jsonb", nullable: false, comment: "保留 OTLP 值类型的动态属性")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelemetryLog", x => x.Id);
            },
            comment: "日志记录，可独立于链路存在")
            .Annotation("PartitionTable:Interval", 1)
            .Annotation("PartitionTable:KeyColumn", "Id")
            .Annotation("PartitionTable:KeyType", "SnowflakeId")
            .Annotation("PartitionTable:Strategy", "Range")
            .Annotation("PartitionTable:Unit", "Day");

        migrationBuilder.CreateTable(
            name: "TelemetryMetric",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false, comment: "按接收时间分配的雪花主键"),
                Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, comment: "采样时间"),
                StartTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true, comment: "聚合起始时间"),
                Name = table.Column<string>(type: "text", nullable: false, comment: "指标名称"),
                Description = table.Column<string>(type: "text", nullable: false, comment: "指标描述"),
                Unit = table.Column<string>(type: "text", nullable: false, comment: "计量单位"),
                Type = table.Column<string>(type: "text", nullable: false, comment: "指标类型"),
                Temporality = table.Column<int>(type: "integer", nullable: true, comment: "增量或累计聚合类型"),
                IsMonotonic = table.Column<bool>(type: "boolean", nullable: true, comment: "求和指标是否单调递增"),
                Flags = table.Column<long>(type: "bigint", nullable: false, comment: "数据点标志，包括无记录标记"),
                IntValue = table.Column<long>(type: "bigint", nullable: true, comment: "整数采样值"),
                DoubleValue = table.Column<double>(type: "double precision", nullable: true, comment: "浮点采样值"),
                Histogram = table.Column<string>(type: "jsonb", nullable: true, comment: "显式桶直方图及统计值"),
                ServiceName = table.Column<string>(type: "text", nullable: true, comment: "服务名称"),
                ServiceInstanceId = table.Column<string>(type: "text", nullable: true, comment: "服务实例标识"),
                Environment = table.Column<string>(type: "text", nullable: true, comment: "部署环境"),
                Resource = table.Column<string>(type: "jsonb", nullable: false, comment: "资源及其模式地址"),
                Scope = table.Column<string>(type: "jsonb", nullable: false, comment: "采集范围及其模式地址"),
                Attributes = table.Column<string>(type: "jsonb", nullable: false, comment: "保留 OTLP 值类型的动态属性")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelemetryMetric", x => x.Id);
            },
            comment: "按资源、范围和属性区分的单个指标采样点")
            .Annotation("PartitionTable:Interval", 1)
            .Annotation("PartitionTable:KeyColumn", "Id")
            .Annotation("PartitionTable:KeyType", "SnowflakeId")
            .Annotation("PartitionTable:Strategy", "Range")
            .Annotation("PartitionTable:Unit", "Day");

        migrationBuilder.CreateTable(
            name: "TelemetrySpan",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false, comment: "按接收时间分配的雪花主键"),
                TraceId = table.Column<string>(type: "text", nullable: false, comment: "链路标识的小写十六进制表示"),
                SpanId = table.Column<string>(type: "text", nullable: false, comment: "节点标识"),
                ParentSpanId = table.Column<string>(type: "text", nullable: true, comment: "父节点标识，根节点为空"),
                Name = table.Column<string>(type: "text", nullable: false, comment: "操作名称"),
                Kind = table.Column<int>(type: "integer", nullable: false, comment: "节点种类"),
                StartTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, comment: "操作开始时间"),
                Duration = table.Column<long>(type: "bigint", nullable: false, comment: "原始纳秒耗时"),
                StatusCode = table.Column<int>(type: "integer", nullable: false, comment: "原始执行状态，未设置与成功不同"),
                StatusMessage = table.Column<string>(type: "text", nullable: true, comment: "状态描述"),
                TraceState = table.Column<string>(type: "text", nullable: false, comment: "传播状态"),
                Flags = table.Column<long>(type: "bigint", nullable: false, comment: "节点标志"),
                Events = table.Column<string>(type: "jsonb", nullable: false, comment: "事件及异常摘要"),
                Links = table.Column<string>(type: "jsonb", nullable: false, comment: "跨链路引用"),
                ServiceName = table.Column<string>(type: "text", nullable: true, comment: "服务名称"),
                ServiceInstanceId = table.Column<string>(type: "text", nullable: true, comment: "服务实例标识"),
                Environment = table.Column<string>(type: "text", nullable: true, comment: "部署环境"),
                Resource = table.Column<string>(type: "jsonb", nullable: false, comment: "资源及其模式地址"),
                Scope = table.Column<string>(type: "jsonb", nullable: false, comment: "采集范围及其模式地址"),
                Attributes = table.Column<string>(type: "jsonb", nullable: false, comment: "保留 OTLP 值类型的动态属性")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelemetrySpan", x => x.Id);
            },
            comment: "独立入库的链路节点，不要求父节点已到达")
            .Annotation("PartitionTable:Interval", 1)
            .Annotation("PartitionTable:KeyColumn", "Id")
            .Annotation("PartitionTable:KeyType", "SnowflakeId")
            .Annotation("PartitionTable:Strategy", "Range")
            .Annotation("PartitionTable:Unit", "Day");

        migrationBuilder.CreateIndex(
            name: "IX_TelemetryLog_ServiceName_Timestamp",
            table: "TelemetryLog",
            columns: new[] { "ServiceName", "Timestamp" });

        migrationBuilder.CreateIndex(
            name: "IX_TelemetryLog_Timestamp",
            table: "TelemetryLog",
            column: "Timestamp");

        migrationBuilder.CreateIndex(
            name: "IX_TelemetryLog_TraceId_SpanId",
            table: "TelemetryLog",
            columns: new[] { "TraceId", "SpanId" });

        migrationBuilder.CreateIndex(
            name: "IX_TelemetryMetric_ServiceName_Name_Timestamp",
            table: "TelemetryMetric",
            columns: new[] { "ServiceName", "Name", "Timestamp" });

        migrationBuilder.CreateIndex(
            name: "IX_TelemetryMetric_Timestamp",
            table: "TelemetryMetric",
            column: "Timestamp");

        migrationBuilder.CreateIndex(
            name: "IX_TelemetrySpan_ServiceName_StartTime",
            table: "TelemetrySpan",
            columns: new[] { "ServiceName", "StartTime" });

        migrationBuilder.CreateIndex(
            name: "IX_TelemetrySpan_StartTime",
            table: "TelemetrySpan",
            column: "StartTime");

        migrationBuilder.CreateIndex(
            name: "IX_TelemetrySpan_TraceId_SpanId",
            table: "TelemetrySpan",
            columns: new[] { "TraceId", "SpanId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TelemetryLog");

        migrationBuilder.DropTable(
            name: "TelemetryMetric");

        migrationBuilder.DropTable(
            name: "TelemetrySpan");
    }
}
