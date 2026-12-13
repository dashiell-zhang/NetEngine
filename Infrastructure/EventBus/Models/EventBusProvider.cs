namespace EventBus.Models;

/// <summary>
/// 选择宿主使用的事件存储后端
/// </summary>
public enum EventBusProvider
{
    /// <summary>
    /// 使用 Redis Streams
    /// </summary>
    Redis,

    /// <summary>
    /// 使用 EF Core 关系数据库
    /// </summary>
    Database
}
