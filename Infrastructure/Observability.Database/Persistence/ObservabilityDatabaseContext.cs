using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Observability.Database.Database.Generated;
using Repository.Core.Bases;
using Repository.Core.Extensions;

namespace Observability.Database.Persistence;

/// <summary>观测存储写模型和分区声明</summary>
public class ObservabilityDatabaseContext : RepositoryDbContext
{

    /// <summary>观测库独立迁移历史表</summary>
    public const string MigrationHistoryTable = "__EFMigrationsHistory_Observability";


    /// <summary>创建观测写上下文</summary>
    public ObservabilityDatabaseContext(DbContextOptions<ObservabilityDatabaseContext> options) : base(options)
    {

    }


    /// <summary>共享只读模型的构造入口</summary>
    protected ObservabilityDatabaseContext(DbContextOptions options) : base(options)
    {

    }


    /// <summary>日志记录</summary>
    public DbSet<TelemetryLog> TelemetryLog => Set<TelemetryLog>();


    /// <summary>追踪节点</summary>
    public DbSet<TelemetrySpan> TelemetrySpan => Set<TelemetrySpan>();


    /// <summary>指标数据点</summary>
    public DbSet<TelemetryMetric> TelemetryMetric => Set<TelemetryMetric>();


    /// <summary>在数据库内按 OTLP 资源属性键读取主机名，仅用于 EF 查询</summary>
    public static string? MachineName(string resource) => throw new NotSupportedException();


    /// <summary>读取用于区分同名服务指标序列的资源命名空间</summary>
    public static string? ServiceNamespace(string resource) => throw new NotSupportedException();


    /// <summary>应用实体说明、按天分区配置和资源属性查询映射</summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {

        modelBuilder.ApplyModelDocumentation(this);
        modelBuilder.ApplyPartitionTables(this);
        MapResourceAttribute(modelBuilder.HasDbFunction(() => MachineName(null!)), "host.name");
        MapResourceAttribute(modelBuilder.HasDbFunction(() => ServiceNamespace(null!)), "service.namespace");

    }


    /// <summary>将所需的 JSONB 资源属性投影为文本，命名空间同时保留整数标识语义</summary>
    private static void MapResourceAttribute(DbFunctionBuilder function, string key)
    {

        function.HasParameter("resource").HasStoreType("jsonb");
        var textMapping = new StringTypeMapping("text", System.Data.DbType.String);
        function.HasTranslation(arguments =>
        {
            var attribute = new SqlFunctionExpression("jsonb_path_query_first",
                [arguments[0], new SqlFragmentExpression($"'$.data.attributes[*] ? (@.key == \"{key}\")'")],
                true, [true, false], typeof(string), arguments[0].TypeMapping);
            SqlFunctionExpression Read(string field) => new("jsonb_extract_path_text",
                [attribute, new SqlFragmentExpression("'value'"), new SqlFragmentExpression(field)],
                true, [true, false, false], typeof(string), textMapping);
            var text = Read("'stringValue'");
            return key == "service.namespace"
                ? new SqlFunctionExpression("COALESCE", [text, Read("'intValue'")], true, [false, false], typeof(string), textMapping)
                : text;
        });

    }

}