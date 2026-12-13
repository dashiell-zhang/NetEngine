using EventBus.Messaging;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Text.Json;

namespace EventBus.Listeners;

/// <summary>
/// 保存监听方法的依赖注入解析和调用信息
/// </summary>
internal sealed record EventListener(Func<IServiceProvider, object> ResolveService, MethodInfo Method, Type? ParameterType, bool HasCancellationToken)
{

    /// <summary>
    /// 在独立异步作用域中执行监听，仅在调用期间传递宿主停机通知
    /// </summary>
    internal async Task InvokeAsync(IServiceProvider services, string? payload, CancellationToken cancellationToken)
    {

        await using var scope = services.CreateAsyncScope();
        var instance = ResolveService(scope.ServiceProvider);
        var arguments = new object?[Method.GetParameters().Length];
        if (ParameterType != null)
        {
            if (payload is null)
            {
                throw new InvalidOperationException($"监听方法要求有参数，但事件记录缺少参数：{Method}");
            }
            arguments[0] = JsonSerializer.Deserialize(payload, ParameterType, EventSerialization.Options);
        }
        using var invocationStopping = HasCancellationToken ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (invocationStopping != null)
        {
            arguments[^1] = invocationStopping.Token;
        }
        var result = Method.Invoke(instance, BindingFlags.DoNotWrapExceptions, binder: null, parameters: arguments, culture: null);
        if (result is Task task)
        {
            await task.ConfigureAwait(false);
        }
        else if (result is ValueTask valueTask)
        {
            await valueTask.ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException($"事件监听方法没有返回可等待的结果：{Method}");
        }

    }

}
