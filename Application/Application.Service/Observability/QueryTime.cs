namespace Application.Service.Observability;

/// <summary>将查询边界对齐到观测库可表示的 UTC 微秒</summary>
internal static class QueryTime
{

    /// <summary>包含起点和排除终点均取不早于原时刻的第一个微秒</summary>
    internal static DateTimeOffset Ceiling(DateTimeOffset time)
    {

        var floor = Floor(time);
        if (floor == time) return floor;
        return DateTimeOffset.MaxValue - floor < TimeSpan.FromMicroseconds(1) ? DateTimeOffset.MaxValue : floor.AddMicroseconds(1);

    }


    /// <summary>包含终点的后查范围取不晚于原时刻的最后一个微秒</summary>
    internal static DateTimeOffset Floor(DateTimeOffset time) => time.ToUniversalTime().AddTicks(-(time.UtcTicks % TimeSpan.TicksPerMicrosecond));

}