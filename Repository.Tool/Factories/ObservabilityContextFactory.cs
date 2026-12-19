using Microsoft.EntityFrameworkCore.Design;
using Observability.Database.Persistence;
using Repository.Tool.Configuration;
using System.ComponentModel.DataAnnotations;

namespace Repository.Tool.Factories;

/// <summary>离线创建启用分区迁移的观测写模型</summary>
[Display(Name = "可观测性（Observability）", Order = 4)]
public sealed class ObservabilityContextFactory : IDesignTimeDbContextFactory<ObservabilityDatabaseContext>
{

    /// <summary>使用观测库的连接与独立历史表</summary>
    public ObservabilityDatabaseContext CreateDbContext(string[] args)
    {

        return new ObservabilityDatabaseContext(ToolDatabaseOptions.Build<ObservabilityDatabaseContext>("Observability", ObservabilityDatabaseContext.MigrationHistoryTable, true, args));

    }

}