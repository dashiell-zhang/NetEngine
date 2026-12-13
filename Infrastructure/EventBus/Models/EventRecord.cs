namespace EventBus.Models;

/// <summary>
/// 已保存事件及其后端读取位置，空消息表示只推进位置而不派发的无效记录
/// </summary>
/// <param name="Position">由后端解释的读取位置</param>
/// <param name="PublishedAt">后端记录事件的时间，空消息时不使用</param>
/// <param name="Message">事件内容，为 null 表示后端已记录异常且消费方应跳过该记录</param>
public sealed record EventRecord(string Position, DateTimeOffset PublishedAt, EventEnvelope? Message);
