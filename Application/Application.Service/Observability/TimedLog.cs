using IdentifierGenerator;
using Observability.Database.Persistence;

namespace Application.Service.Observability;

/// <summary>日志列表和链路预览共用的数据库时间投影</summary>
internal sealed class TimedLog
{

    /// <summary>原始日志记录</summary>
    public required TelemetryLog Log { get; init; }


    /// <summary>用于筛选、排序及展示的有效时间</summary>
    public DateTimeOffset Time { get; init; }


    /// <summary>按事件、观察、接收时间依次回退，使用数据库可翻译的整数除法还原雪花时间</summary>
    internal static IQueryable<TimedLog> From(IQueryable<TelemetryLog> logs)
    {

        var epoch = DateTimeOffset.FromUnixTimeMilliseconds(SnowflakeIdLayout.EpochMilliseconds);
        const long idsPerMillisecond = 1L << SnowflakeIdLayout.TimestampLeftShift;
        return logs.Select(log => new TimedLog
        {
            Log = log,
            Time = log.Timestamp ?? log.ObservedTimestamp ?? epoch.AddMilliseconds(log.Id / idsPerMillisecond)
        });

    }

}