using Observability.Database.Persistence;
using Observability.Server.Models;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Metrics.V1;

namespace Observability.Server.Processors;

/// <summary>按资源和采集范围展开 OTLP 请求，不依赖业务实体或 HTTP 请求上下文</summary>
internal static class OtlpMapper
{

    /// <summary>转换可独立于追踪上报的日志</summary>
    public static TelemetryBatch<TelemetryLog> Logs(ExportLogsServiceRequest request, ReceiverOptions options)
    {

        var batch = new TelemetryBatch<TelemetryLog>(options);
        foreach (var resource in request.ResourceLogs)
        {
            batch.SetResource(resource.Resource, resource.SchemaUrl);
            foreach (var scope in resource.ScopeLogs)
            {
                batch.SetScope(scope.Scope, scope.SchemaUrl);
                foreach (var log in scope.LogRecords)
                {
                    var body = log.Body;
                    batch.Add(new TelemetryLog
                    {
                        Timestamp = OtlpValues.Timestamp(log.TimeUnixNano),
                        ObservedTimestamp = OtlpValues.Timestamp(log.ObservedTimeUnixNano),
                        TraceId = OtlpValues.Identifier(log.TraceId, 16),
                        SpanId = OtlpValues.Identifier(log.SpanId, 8),
                        Flags = log.Flags,
                        SeverityNumber = (int)log.SeverityNumber,
                        SeverityText = log.SeverityText,
                        EventName = log.EventName,
                        BodyType = body?.ValueCase.ToString(),
                        Body = body is null ? null : body.ValueCase == AnyValue.ValueOneofCase.StringValue ? body.StringValue : OtlpValues.Json(body),
                        Attributes = OtlpValues.Json(log.Attributes)
                    });
                }
            }
        }
        return batch;

    }


    /// <summary>校验节点身份与时间，允许父节点缺失或延迟到达</summary>
    public static TelemetryBatch<TelemetrySpan> Traces(ExportTraceServiceRequest request, ReceiverOptions options)
    {

        var batch = new TelemetryBatch<TelemetrySpan>(options);
        foreach (var resource in request.ResourceSpans)
        {
            batch.SetResource(resource.Resource, resource.SchemaUrl);
            foreach (var scope in resource.ScopeSpans)
            {
                batch.SetScope(scope.Scope, scope.SchemaUrl);
                foreach (var span in scope.Spans)
                {
                    var traceId = OtlpValues.Identifier(span.TraceId, 16);
                    var spanId = OtlpValues.Identifier(span.SpanId, 8);
                    var parentId = OtlpValues.Identifier(span.ParentSpanId, 8);
                    if (traceId is null || spanId is null || (span.ParentSpanId.Length != 0 && parentId is null) ||
                        string.IsNullOrEmpty(span.Name) || OtlpValues.Timestamp(span.StartTimeUnixNano) is not { } start ||
                        span.EndTimeUnixNano < span.StartTimeUnixNano || span.EndTimeUnixNano - span.StartTimeUnixNano > long.MaxValue)
                    {
                        batch.Reject();
                        continue;
                    }

                    batch.Add(new TelemetrySpan
                    {
                        TraceId = traceId,
                        SpanId = spanId,
                        ParentSpanId = parentId,
                        TraceState = span.TraceState,
                        Flags = span.Flags,
                        Name = span.Name,
                        Kind = (int)span.Kind,
                        StartTime = start,
                        Duration = (long)(span.EndTimeUnixNano - span.StartTimeUnixNano),
                        StatusCode = (int)(span.Status?.Code ?? 0),
                        StatusMessage = span.Status?.Message,
                        Attributes = OtlpValues.Json(span.Attributes),
                        Events = OtlpValues.Json(span.Events),
                        Links = OtlpValues.Json(span.Links)
                    });
                }
            }
        }
        return batch;

    }


    /// <summary>按数据点持久化计量值，拒绝未实现的指标类型</summary>
    public static TelemetryBatch<TelemetryMetric> Metrics(ExportMetricsServiceRequest request, ReceiverOptions options)
    {

        var batch = new TelemetryBatch<TelemetryMetric>(options);
        foreach (var resource in request.ResourceMetrics)
        {
            batch.SetResource(resource.Resource, resource.SchemaUrl);
            foreach (var scope in resource.ScopeMetrics)
            {
                batch.SetScope(scope.Scope, scope.SchemaUrl);
                foreach (var metric in scope.Metrics)
                {
                    switch (metric.DataCase)
                    {
                        case Metric.DataOneofCase.Sum when !ValidTemporality(metric.Sum.AggregationTemporality):
                            batch.Reject(metric.Sum.DataPoints.Count);
                            break;
                        case Metric.DataOneofCase.Histogram when !ValidTemporality(metric.Histogram.AggregationTemporality):
                            batch.Reject(metric.Histogram.DataPoints.Count);
                            break;
                        case Metric.DataOneofCase.Gauge:
                        case Metric.DataOneofCase.Sum:
                            foreach (var point in metric.Gauge?.DataPoints ?? metric.Sum.DataPoints)
                                AddNumber(batch, metric, point);
                            break;
                        case Metric.DataOneofCase.Histogram:
                            foreach (var point in metric.Histogram.DataPoints)
                                AddHistogram(batch, metric, point);
                            break;
                        case Metric.DataOneofCase.ExponentialHistogram:
                            batch.Reject(metric.ExponentialHistogram.DataPoints.Count);
                            break;
                        case Metric.DataOneofCase.Summary:
                            batch.Reject(metric.Summary.DataPoints.Count);
                            break;
                        default:
                            batch.SkipUntypedMetric();
                            break;
                    }
                }
            }
        }
        return batch;

    }


    /// <summary>求和及直方图必须明确使用增量或累计聚合</summary>
    private static bool ValidTemporality(AggregationTemporality temporality) => temporality is AggregationTemporality.Delta or AggregationTemporality.Cumulative;


    /// <summary>瞬时值忽略采集起点，求和校验时间区间，允许无数据标志单独上报</summary>
    private static void AddNumber(TelemetryBatch<TelemetryMetric> batch, Metric metric, NumberDataPoint point)
    {

        var start = metric.Sum == null ? 0UL : point.StartTimeUnixNano;
        if (string.IsNullOrEmpty(metric.Name) || point.TimeUnixNano == 0 || start > point.TimeUnixNano ||
            (point.ValueCase == NumberDataPoint.ValueOneofCase.None && (point.Flags & 1) == 0))
        {
            batch.Reject();
            return;
        }

        batch.Add(new TelemetryMetric
        {
            Name = metric.Name,
            Unit = metric.Unit,
            Description = metric.Description,
            Type = metric.DataCase.ToString(),
            Timestamp = OtlpValues.Timestamp(point.TimeUnixNano)!.Value,
            StartTime = OtlpValues.Timestamp(start),
            Temporality = (int?)metric.Sum?.AggregationTemporality,
            IsMonotonic = metric.Sum?.IsMonotonic,
            IntValue = point.ValueCase == NumberDataPoint.ValueOneofCase.AsInt ? point.AsInt : null,
            DoubleValue = point.ValueCase == NumberDataPoint.ValueOneofCase.AsDouble ? point.AsDouble : null,
            Flags = point.Flags,
            Attributes = OtlpValues.Json(point.Attributes)
        });

    }


    /// <summary>保留显式桶边界、整数计数及可选统计值</summary>
    private static void AddHistogram(TelemetryBatch<TelemetryMetric> batch, Metric metric, HistogramDataPoint point)
    {

        if (string.IsNullOrEmpty(metric.Name) || point.TimeUnixNano == 0 || point.StartTimeUnixNano > point.TimeUnixNano ||
            (point.Count == 0 && point.HasSum && point.Sum != 0) || !ValidBuckets(point))
        {
            batch.Reject();
            return;
        }

        batch.Add(new TelemetryMetric
        {
            Name = metric.Name,
            Unit = metric.Unit,
            Description = metric.Description,
            Type = metric.DataCase.ToString(),
            Timestamp = OtlpValues.Timestamp(point.TimeUnixNano)!.Value,
            StartTime = OtlpValues.Timestamp(point.StartTimeUnixNano),
            Temporality = (int)metric.Histogram.AggregationTemporality,
            Flags = point.Flags,
            Histogram = OtlpValues.Json(point),
            Attributes = OtlpValues.Json(point.Attributes)
        });

    }


    /// <summary>可省略整组桶，但提供时必须严格递增并与总数一致</summary>
    private static bool ValidBuckets(HistogramDataPoint point)
    {

        if (point.BucketCounts.Count == 0)
            return point.ExplicitBounds.Count == 0;
        if (point.BucketCounts.Count != point.ExplicitBounds.Count + 1)
            return false;

        var previous = double.NegativeInfinity;
        foreach (var bound in point.ExplicitBounds)
        {
            if (!double.IsFinite(bound) || bound <= previous)
                return false;
            previous = bound;
        }

        var remaining = point.Count;
        foreach (var count in point.BucketCounts)
        {
            if (count > remaining)
                return false;
            remaining -= count;
        }
        return remaining == 0;

    }

}