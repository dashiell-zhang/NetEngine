namespace Admin.App.Pages.Observability;

/// <summary>校验观测页面的本地时间输入和查询范围</summary>
internal static class ObservationTime
{

    /// <summary>日志与链路列表共用的小时范围，零表示自定义时间</summary>
    internal static readonly (int Value, string Label)[] HourOptions = [(1, "最近 1 小时"), (6, "最近 6 小时"), (24, "最近 24 小时"), (168, "最近 7 天"), (0, "自定义时间")];

    internal const string InvalidRange = "请填写有效的开始和结束时间，查询范围须大于零且不超过七天";


    /// <summary>未编辑的端点沿用原始时刻，避免夏令时回拨时重新推断偏移量</summary>
    internal static bool TryRange(DateTime? from, DateTime? until, out DateTimeOffset start, out DateTimeOffset end, DateTimeOffset? previousStart = null, DateTimeOffset? previousEnd = null)
    {

        end = default;
        return TryLocal(from, previousStart, out start) && TryLocal(until, previousEnd, out end) && start < end && end - start <= TimeSpan.FromDays(7);

    }


    /// <summary>排除空值、夏令时跳过的本地时刻和超出 UTC 可表示范围的输入</summary>
    private static bool TryLocal(DateTime? input, DateTimeOffset? previous, out DateTimeOffset result)
    {

        result = default;
        if (input is not { } time) return false;
        if (previous is { } instant && time == instant.LocalDateTime)
        {
            result = instant;
            return true;
        }
        var local = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
        if (TimeZoneInfo.Local.IsInvalidTime(local)) return false;
        var offset = TimeZoneInfo.Local.GetUtcOffset(local);
        var ticks = local.Ticks - offset.Ticks;
        if (ticks <= DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) return false;
        result = new(local, offset);
        return true;

    }

}