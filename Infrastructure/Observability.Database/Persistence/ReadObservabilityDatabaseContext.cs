using Microsoft.EntityFrameworkCore;

namespace Observability.Database.Persistence;

/// <summary>复用观测写模型的查询上下文</summary>
public sealed class ReadObservabilityDatabaseContext(DbContextOptions<ReadObservabilityDatabaseContext> options) : ObservabilityDatabaseContext(options)
{

}