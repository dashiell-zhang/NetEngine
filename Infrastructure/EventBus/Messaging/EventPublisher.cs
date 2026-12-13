using EventBus.Models;
using Microsoft.Extensions.DependencyInjection;

namespace EventBus.Messaging;

/// <summary>
/// 按名称发布可携带 JSON 参数的事件
/// </summary>
internal sealed class EventPublisher(IServiceProvider services) : IEventPublisher
{

    /// <summary>
    /// 校验事件名称并将序列化的参数保存到后端
    /// </summary>
    public Task PublishAsync(string name, object? parameter, CancellationToken cancellationToken = default)
    {

        var payload = EventSerialization.Serialize(name, parameter, cancellationToken);
        var transport = services.GetRequiredService<IEventTransport>();
        return transport.AppendAsync(new EventEnvelope(Guid.NewGuid(), name, payload), cancellationToken);

    }

}
