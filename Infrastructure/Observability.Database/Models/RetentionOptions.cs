namespace Observability.Database.Models;

/// <summary>各信号按接收时间保留的天数</summary>
public sealed class RetentionOptions
{

    /// <summary>日志保留天数</summary>
    public int LogsDays { get; set; } = 15;


    /// <summary>链路保留天数</summary>
    public int TracesDays { get; set; } = 7;


    /// <summary>指标保留天数</summary>
    public int MetricsDays { get; set; } = 30;

}