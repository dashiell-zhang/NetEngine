using Microsoft.EntityFrameworkCore;
using Observability.Database.Persistence;

namespace Observability.Database.Query;

/// <summary>从符合时间和来源条件的观测资源中读取筛选候选</summary>
public static class ResourceQueries
{

    /// <summary>数据库去重后按请求模型的 UTF-16 长度和空白规则筛选机器名称</summary>
    public static async Task<string[]> MachineNamesAsync(this IQueryable<string> resources, CancellationToken cancellationToken, int? limit = null)
    {

        var query = resources.Select(resource => ObservabilityDatabaseContext.MachineName(resource)!)
            .Where(name => !string.IsNullOrWhiteSpace(name) && name.Length <= 256)
            .Distinct().OrderBy(name => name);
        var names = new List<string>();
        await foreach (var name in query.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 256) continue;
            names.Add(name);
            if (names.Count == limit) break;
        }
        return [.. names];

    }

}