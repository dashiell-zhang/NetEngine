using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using QueueTask.Database.Models;
using Repository.Core.Diagnostics;
using System.Runtime.CompilerServices;

namespace QueueTask.Database.Tracing;

/// <summary>
/// 在主记录保存成功且调用方事务尚未提交时，隔离写入本批次的队列上下文
/// </summary>
internal sealed class QueueTaskTraceInterceptor : SaveChangesInterceptor
{

    // 以事务实例为边界，未保存即回滚的任务不会跟随池化上下文进入下一事务
    private readonly ConditionalWeakTable<IDbContextTransaction, List<(Models.QueueTask Task, string Parent, string? State)>> pending = new();


    /// <summary>
    /// 本业务库的队列追踪附表诊断
    /// </summary>
    internal TraceTableDiagnostics Diagnostics { get; } = new("队列");


    /// <summary>
    /// 挂起已分配任务编号的传播信息，不提前保存业务变更
    /// </summary>
    internal void Enqueue(IDbContextTransaction transaction, Models.QueueTask task, string parent, string? state)
    {

        pending.GetOrCreateValue(transaction).Add((task, parent, state));

    }


    /// <summary>
    /// 处理同步保存的任务，不改变调用方的保存计数
    /// </summary>
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {

        return FlushAsync(eventData.Context!, result, false, CancellationToken.None).GetAwaiter().GetResult();

    }


    /// <summary>
    /// 处理异步保存的任务，不改变调用方的保存计数
    /// </summary>
    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {

        return FlushAsync(eventData.Context!, result, true, cancellationToken);

    }


    /// <summary>
    /// 以单独的保存点批量写入本次已保存的任务，避免对原上下文递归调用 SaveChanges
    /// </summary>
    private async ValueTask<int> FlushAsync(DbContext db, int result, bool asynchronous, CancellationToken cancellationToken)
    {

        if (db.Database.CurrentTransaction is not { } transaction || !pending.Remove(transaction, out var rows))
        {
            return result;
        }

        rows.RemoveAll(row => db.Entry(row.Task).State is EntityState.Detached or EntityState.Deleted);
        if (result == 0 || rows.Count == 0 || !transaction.SupportsSavepoints)
        {
            return result;
        }

        // 仅使用带引号的模型标识符拼接命令，四个数组均由 EF 作为参数传入
        var entity = db.Model.FindEntityType(typeof(QueueTaskTrace))!;
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        var helper = db.GetService<ISqlGenerationHelper>();
        var tableName = helper.DelimitIdentifier(table.Name, table.Schema);
        string[] fields = [nameof(QueueTaskTrace.Id), nameof(QueueTaskTrace.CreateTime), nameof(QueueTaskTrace.TraceParent), nameof(QueueTaskTrace.TraceState)];
        var columns = string.Join(", ", fields.Select(field => helper.DelimitIdentifier(entity.FindProperty(field)!.GetColumnName(table)!)));
        var sql = $"INSERT INTO {tableName} ({columns}) SELECT * FROM unnest({{0}}, {{1}}, {{2}}, {{3}})";
        object[] parameters = [
            rows.Select(row => row.Task.Id).ToArray(),
            rows.Select(row => row.Task.CreateTime).ToArray(),
            rows.Select(row => row.Parent).ToArray(),
            rows.Select(row => row.State).ToArray()
        ];

        const string savepoint = "queue_task_trace";
        if (asynchronous) await transaction.CreateSavepointAsync(savepoint, cancellationToken).ConfigureAwait(false);
        else transaction.CreateSavepoint(savepoint);

        try
        {
            if (asynchronous) await db.Database.ExecuteSqlRawAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            else db.Database.ExecuteSqlRaw(sql, parameters);
        }
        catch (PostgresException exception) when (TraceTableDiagnostics.IsTraceError(exception))
        {
            // 只有回滚附表命令成功后才能继续使用主事务
            if (asynchronous) await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
            else transaction.RollbackToSavepoint(savepoint);
            Diagnostics.ReportFailure(exception);
        }

        if (asynchronous) await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
        else transaction.ReleaseSavepoint(savepoint);
        cancellationToken.ThrowIfCancellationRequested();
        return result;

    }

}
