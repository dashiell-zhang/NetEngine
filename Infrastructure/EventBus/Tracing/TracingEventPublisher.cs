using EventBus.Messaging;
using EventBus.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Observability.Core.Tracing;
using System.Diagnostics;

namespace EventBus.Tracing;

/// <summary>
/// 启用追踪时跟踪事件从发布到后端确认的耗时
/// </summary>
internal sealed class TracingEventPublisher(IServiceProvider services, IOptions<EventBusOptions> options) : IEventPublisher
{

    /// <summary>
    /// 先按原协议校验参数并生成载荷，保持同步校验异常的行为
    /// </summary>
    public Task PublishAsync(string name, object? parameter, CancellationToken cancellationToken = default)
    {

        var payload = EventSerialization.Serialize(name, parameter, cancellationToken);
        return AppendAsync(services.GetRequiredService<IEventTransport>(), name, payload, cancellationToken);

    }


    /// <summary>
    /// 仅在启动阶段选定传播时随消息保存上下文，失败保持原异常
    /// </summary>
    private async Task AppendAsync(IEventTransport transport, string name, string? payload, CancellationToken cancellationToken)
    {

        var id = Guid.NewGuid();
        using var scope = EventTracing.StartPublisher(name, id);
        var activity = scope.Activity;
        try
        {
            var message = options.Value.PropagateContext && W3CTraceContext.TryGet(activity ?? Activity.Current, out var parent, out var state)
                ? EventEnvelope.Create(id, name, payload, parent, state)
                : new EventEnvelope(id, name, payload);
            await transport.AppendAsync(message, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            activity?.SetTag("netengine.cancelled", true);
            throw;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error).SetTag("error.type", exception.GetType().FullName);
            throw;
        }

    }

}
