namespace TaskService.Core.QueueTask;

/// <summary>
/// 表示队列任务明确失败并应停止自动重试
/// </summary>
public sealed class NonRetryableQueueTaskException(string message) : Exception(message);
