using System.Text.Json;
using System.Text.Json.Serialization;

namespace Application.Service.Observability;

/// <summary>显式桶耗时分布，按 OTLP 原始单位差分后再转换为毫秒</summary>
internal sealed class MetricHistogram
{

    private static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
        MaxDepth = 128
    };


    /// <summary>样本总数</summary>
    public ulong Count { get; init; }


    /// <summary>可选的耗时总和</summary>
    public double? Sum { get; init; }


    /// <summary>有限的桶上界</summary>
    public double[] ExplicitBounds { get; init; } = [];


    /// <summary>各独立区间的样本数，最后一个桶无上界</summary>
    public ulong[] BucketCounts { get; init; } = [];


    /// <summary>读取接收端保存的 Protobuf JSON，缺省计数为零</summary>
    internal static MetricHistogram? Read(string? json) => json == null ? null : JsonSerializer.Deserialize<MetricHistogram>(json, options);


    /// <summary>同一累计周期按桶相减，累计值回退视为重新计数</summary>
    internal MetricHistogram Difference(MetricHistogram previous)
    {

        if (Count < previous.Count || Sum < previous.Sum) return this;
        var compatible = ExplicitBounds.AsSpan().SequenceEqual(previous.ExplicitBounds) && BucketCounts.Length == previous.BucketCounts.Length;
        var counts = compatible ? new ulong[BucketCounts.Length] : [];
        for (var index = 0; index < counts.Length; index++)
        {
            if (BucketCounts[index] < previous.BucketCounts[index]) return this;
            counts[index] = BucketCounts[index] - previous.BucketCounts[index];
        }
        return new()
        {
            Count = Count - previous.Count,
            Sum = Sum - (previous.Count == 0 ? 0 : previous.Sum),
            ExplicitBounds = compatible ? ExplicitBounds : [],
            BucketCounts = counts
        };

    }


    /// <summary>同一统计窗口内的加权均值和合并桶分位数</summary>
    internal sealed class Distribution
    {

        private double? sum = 0;
        private double[]? bounds;
        private Dictionary<double, double[]>? limitsByScale;
        private double[]? counts;
        private bool compatible = true;


        /// <summary>未上报与实测零次分开表示</summary>
        internal double? Total { get; private set; }


        /// <summary>按样本量加权的平均耗时</summary>
        internal double? Average => Total > 0 ? sum / Total : null;


        /// <summary>合并耗时总数、总和及换算到毫秒后边界一致的桶</summary>
        internal void Add(MetricHistogram sample, double milliseconds, bool quantiles = false)
        {

            Total = (Total ?? 0) + sample.Count;
            if (sample.Count == 0) return;
            sum = sum + sample.Sum * milliseconds is double value && double.IsFinite(value) && value >= 0 ? value : null;
            if (!quantiles || !compatible) return;
            var limits = sample.ExplicitBounds;
            if (limits.Length == 0 || sample.BucketCounts.Length != limits.Length + 1 || !MergeBounds(limits, milliseconds))
            {
                compatible = false;
                return;
            }
            counts ??= new double[limits.Length + 1];
            for (var index = 0; index < counts.Length; index++)
                counts[index] += sample.BucketCounts[index];

        }


        /// <summary>同单位严格比较原始边界，新单位与所有已有单位核对后取较小的毫秒边界</summary>
        private bool MergeBounds(double[] limits, double milliseconds)
        {

            limitsByScale ??= [];
            if (limitsByScale.TryGetValue(milliseconds, out var existing)) return limits.AsSpan().SequenceEqual(existing);
            if (bounds != null && bounds.Length != limits.Length) return false;
            var converted = Array.ConvertAll(limits, limit => limit * milliseconds);
            for (var index = 0; index < converted.Length; index++)
            {
                var value = converted[index];
                if (!double.IsFinite(value) || value < 0) return false;
                foreach (var (scale, previous) in limitsByScale)
                    if (!SameBoundary(previous[index] * scale, value)) return false;
                if (bounds != null) converted[index] = Math.Min(bounds[index], value);
            }
            limitsByScale.Add(milliseconds, limits);
            bounds = converted;
            return true;

        }


        /// <summary>跨单位换算允许正数边界相差最多四个浮点步长，零边界始终精确匹配</summary>
        private static bool SameBoundary(double expected, double actual)
        {

            return expected == actual || expected > 0 && actual > 0 &&
                Math.Abs(BitConverter.DoubleToInt64Bits(expected) - BitConverter.DoubleToInt64Bits(actual)) <= 4;

        }


        /// <summary>在目标桶内线性插值，缺桶或落入无穷尾桶时不估算</summary>
        internal double? Percentile(double fraction)
        {

            if (!compatible || Total is not > 0 || bounds == null || counts == null) return null;
            var rank = Total.Value * fraction;
            for (var index = 0; index < bounds.Length; index++)
            {
                if (counts[index] > 0 && rank <= counts[index])
                {
                    var lower = index == 0 ? 0 : bounds[index - 1];
                    return lower + (bounds[index] - lower) * (rank / counts[index]);
                }
                rank -= counts[index];
            }
            return null;

        }

    }

}