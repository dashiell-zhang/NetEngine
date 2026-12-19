namespace Application.Service.Observability;

/// <summary>按实际采样时长计算每秒速率，将区间内的变化量按重叠时间分配给图表</summary>
internal sealed class MetricRates(DateTimeOffset start, DateTimeOffset end, TimeSpan step)
{

    private double? coveredChange;
    private readonly double?[] rates = new double?[(int)Math.Ceiling((end - start) / step)];


    /// <summary>获取指定时段的合计速率，没有覆盖的时段留空</summary>
    internal double? this[int index] => rates[index];


    /// <summary>仅将实际采样区间与查询窗口相交的部分计入各时段</summary>
    internal void Add(double change, DateTimeOffset? since, DateTimeOffset until)
    {

        if (since is not { } origin || origin >= until || until <= start || origin >= end) return;
        var rate = change / (until - origin).TotalSeconds;
        if (!double.IsFinite(rate)) return;

        var left = origin < start ? start : origin;
        var limit = until > end ? end : until;
        var index = (int)((left - start).Ticks / step.Ticks);
        while (left < limit)
        {
            var bucketStart = start + index * step;
            var bucketEnd = end - bucketStart < step ? end : bucketStart + step;
            var right = limit < bucketEnd ? limit : bucketEnd;
            var portion = rate * (right - left).TotalSeconds;
            coveredChange = (coveredChange ?? 0) + portion;
            rates[index] = (rates[index] ?? 0) + portion / (bucketEnd - bucketStart).TotalSeconds;
            left = right;
            index++;
        }

    }


    /// <summary>以图表实际分摊的变化量计算全窗口平均速率，无覆盖时留空</summary>
    internal double? Average() => coveredChange / (end - start).TotalSeconds;

}