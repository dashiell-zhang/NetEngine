using EventBus.Models;

namespace EventBus;

/// <summary>
/// 保存与读取广播事件的可替换存储能力
/// </summary>
public interface IEventTransport
{

    /// <summary>
    /// 建立仅包含当前已提交事件的启动位置
    /// </summary>
    Task<string> GetPositionAsync(CancellationToken cancellationToken = default);


    /// <summary>
    /// 独立保存事件并等待后端确认
    /// </summary>
    Task AppendAsync(EventEnvelope message, CancellationToken cancellationToken = default);


    /// <summary>
    /// 按后端提交顺序读取指定位置之后的事件，无效记录使用空消息保留位置
    /// </summary>
    Task<IReadOnlyList<EventRecord>> ReadAsync(string position, int count, CancellationToken cancellationToken = default);


    /// <summary>
    /// 物理清理指定时间之前的事件并保留流的读取位置
    /// </summary>
    Task TrimAsync(DateTimeOffset before, CancellationToken cancellationToken = default);

}
