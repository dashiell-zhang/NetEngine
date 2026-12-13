using EventBus.Listeners;
using EventBus.Models;
using Observability.Core.Tracing;
using System.Diagnostics;

namespace EventBus.Tracing;

/// <summary>
/// 在广播发布和每次独立派发之间传播远程父节点
/// </summary>
internal static class EventTracing
{

    private static readonly ActivitySource Source = new("NetEngine.EventBus");


    /// <summary>
    /// 建立发布活动，使用声明的事件名并避开业务参数
    /// </summary>
    internal static MessagingActivity StartPublisher(string name, Guid eventId)
    {

        var scope = new MessagingActivity(Source, $"EventBus.Publish {name}", ActivityKind.Producer);
        scope.Activity?
            .SetTag("messaging.system", "netengine.eventbus")
            .SetTag("messaging.destination.name", name)
            .SetTag("messaging.operation.type", "send")
            .SetTag("messaging.message.id", eventId.ToString("N"));
        return scope;

    }


    /// <summary>
    /// 每个监听器在独立的派发任务中执行，不继承轮询线程或其他消息的活动
    /// </summary>
    internal static MessagingActivity StartListener(EventListener listener, EventEnvelope message, bool propagateContext)
    {

        var parent = propagateContext ? W3CTraceContext.Parse(message.TraceParent, message.TraceState) : default;
        var scope = new MessagingActivity(Source, $"EventBus.Process {message.EventName}", ActivityKind.Consumer, parent);
        scope.Activity?
            .SetTag("messaging.system", "netengine.eventbus")
            .SetTag("messaging.destination.name", message.EventName)
            .SetTag("messaging.operation.type", "process")
            .SetTag("messaging.message.id", message.EventId.ToString("N"))
            .SetTag("netengine.event.handler", $"{listener.Method.DeclaringType?.Name}.{listener.Method.Name}");
        return scope;

    }

}
