using System.Text.Json;

namespace EventBus.Messaging;

/// <summary>
/// 统一事件名称校验与参数的 JSON 序列化约定
/// </summary>
internal static class EventSerialization
{

    /// <summary>
    /// 发布和监听共用的 JSON 配置
    /// </summary>
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);


    /// <summary>
    /// 先验证事件名称和取消状态，再按需序列化参数
    /// </summary>
    internal static string? Serialize(string name, object? parameter, CancellationToken cancellationToken)
    {

        ValidateName(name);
        cancellationToken.ThrowIfCancellationRequested();
        return parameter is null ? null : JsonSerializer.Serialize(parameter, Options);

    }


    /// <summary>
    /// 校验发布方和订阅方使用的事件名称
    /// </summary>
    internal static string ValidateName(string name)
    {

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 1024)
        {
            throw new ArgumentException("事件名称不能超过 1024 个字符", nameof(name));
        }

        return name;

    }

}
