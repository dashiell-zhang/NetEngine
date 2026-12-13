using Common;
using IdentifierGenerator;
using Microsoft.EntityFrameworkCore;
using QueueTask.Database.Models;
using QueueTask.Database.Tracing;
using System.Diagnostics;
using System.Transactions;

namespace QueueTask.Database;

/// <summary>
/// 将任务固定写入指定业务上下文，复用业务事务或独立提交
/// </summary>
public sealed class QueueTaskProducer<TContext>(TContext db, IDbContextFactory<TContext> factory, IdService idService, QueueTaskTracing<TContext> tracing) : IQueueTaskProducer where TContext : DbContext
{

    /// <summary>
    /// 在同一业务上下文添加任务，不保存或提交调用方事务
    /// </summary>
    public long Create(string name, object? parameter, DateTimeOffset? planTime = null, string? callbackName = null, object? callbackParameter = null, long? parentTaskId = null)
    {

        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("事务入队需要所属业务上下文已经开启显式事务");
        }

        using var scope = tracing.StartProducer(name);
        var producer = scope.Activity;
        try
        {
            var task = CreateRecord(name, parameter, planTime, callbackName, callbackParameter, parentTaskId);
            db.Set<Models.QueueTask>().Add(task);
            if (producer is not null)
            {
                tracing.Capture(db, task, producer);
            }
            return task.Id;
        }
        catch (Exception exception)
        {
            producer?.SetStatus(ActivityStatusCode.Error).SetTag("error.type", exception.GetType().FullName);
            throw;
        }

    }


    /// <summary>
    /// 在新上下文独立保存，失败直接向调用方报告异常
    /// </summary>
    public Task<long> CreateSingleAsync(string name, object? parameter, DateTimeOffset? planTime = null, string? callbackName = null, object? callbackParameter = null, long? parentTaskId = null, CancellationToken cancellationToken = default)
    {

        return tracing.Source is null
            ? CreateStandaloneAsync(name, parameter, planTime, callbackName, callbackParameter, parentTaskId, cancellationToken)
            : CreateTracedAsync(name, parameter, planTime, callbackName, callbackParameter, parentTaskId, cancellationToken);

    }


    /// <summary>
    /// 无追踪时保留原有独立入队的保存路径
    /// </summary>
    private async Task<long> CreateStandaloneAsync(string name, object? parameter, DateTimeOffset? planTime, string? callbackName, object? callbackParameter, long? parentTaskId, CancellationToken cancellationToken)
    {

        using var suppressed = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        var task = CreateRecord(name, parameter, planTime, callbackName, callbackParameter, parentTaskId);
        context.Set<Models.QueueTask>().Add(task);
        await context.SaveChangesAsync(cancellationToken);
        return task.Id;

    }


    /// <summary>
    /// 独立入队时仅在需要跨进程传播时开启显式事务，共同提交任务与附表
    /// </summary>
    private async Task<long> CreateTracedAsync(string name, object? parameter, DateTimeOffset? planTime, string? callbackName, object? callbackParameter, long? parentTaskId, CancellationToken cancellationToken)
    {

        using var scope = tracing.StartProducer(name);
        var producer = scope.Activity;
        try
        {
            using var suppressed = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);
            await using var context = await factory.CreateDbContextAsync(cancellationToken);
            var task = CreateRecord(name, parameter, planTime, callbackName, callbackParameter, parentTaskId);
            context.Set<Models.QueueTask>().Add(task);

            await using var transaction = tracing.Interceptor is not null && producer?.IdFormat == ActivityIdFormat.W3C
                ? await context.Database.BeginTransactionAsync(cancellationToken)
                : null;
            tracing.Capture(context, task, producer);
            await context.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
            return task.Id;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            producer?.SetTag("netengine.task.result", "canceled");
            throw;
        }
        catch (Exception exception)
        {
            producer?.SetStatus(ActivityStatusCode.Error).SetTag("error.type", exception.GetType().FullName);
            throw;
        }

    }


    /// <summary>
    /// 统一校验并序列化入队参数，父任务仅属于当前模块
    /// </summary>
    private Models.QueueTask CreateRecord(string name, object? parameter, DateTimeOffset? planTime, string? callbackName, object? callbackParameter, long? parentTaskId)
    {

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (callbackName is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(callbackName);
        }
        else if (callbackParameter is not null)
        {
            throw new ArgumentException("回调参数需要指定有效回调名称", nameof(callbackName));
        }
        if (planTime < DateTimeOffset.UtcNow)
        {
            throw new ArgumentOutOfRangeException(nameof(planTime), "计划时间不能早于当前时间");
        }

        return new Models.QueueTask
        {
            Id = idService.GetId(),
            Name = name,
            Status = QueueTaskStatus.Pending,
            Parameter = parameter is null ? null : JsonHelper.ObjectCloneJson(parameter),
            PlanTime = planTime?.ToUniversalTime(),
            CallbackName = callbackName,
            CallbackParameter = callbackParameter is null ? null : JsonHelper.ObjectCloneJson(callbackParameter),
            ParentTaskId = parentTaskId
        };

    }

}
