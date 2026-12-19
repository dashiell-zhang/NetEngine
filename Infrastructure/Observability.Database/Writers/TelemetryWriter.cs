using IdentifierGenerator;
using Observability.Database.Persistence;

namespace Observability.Database.Writers;

/// <summary>按接收批次分配雪花主键并提交到观测库</summary>
public sealed class TelemetryWriter(ObservabilityDatabaseContext database, IdService ids)
{

    /// <summary>为一个信号的有效记录执行一次保存，空批次不访问数据库</summary>
    public async Task WriteAsync<TRecord>(IReadOnlyCollection<TRecord> records, CancellationToken cancellationToken) where TRecord : TelemetryRecord
    {

        if (records.Count == 0)
            return;

        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            record.Id = ids.GetId();
        }

        database.Set<TRecord>().AddRange(records);
        await database.SaveChangesAsync(cancellationToken);

    }

}