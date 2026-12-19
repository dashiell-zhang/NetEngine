using Microsoft.OpenApi;
using Observability.Server.Libraries;
using Observability.Server.Processors;
using Observability.Server.Services;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace Observability.Server.Endpoints;

/// <summary>映射 OTLP 二进制导出接口，响应不使用业务 API 的 JSON 包装</summary>
internal static class OtlpEndpoints
{

    /// <summary>为每类信号保留官方请求、响应和拒绝计数语义</summary>
    public static void MapOtlpEndpoints(this WebApplication app)
    {

        var group = app.MapGroup("/v1");
        group.MapPost("/logs", (HttpRequest request, OtlpReceiver receiver, CancellationToken cancellationToken) =>
            receiver.ExportAsync(request, ExportLogsServiceRequest.Parser, OtlpMapper.Logs, batch => new ExportLogsServiceResponse
            {
                PartialSuccess = batch.Rejected == 0 ? null : new ExportLogsPartialSuccess { RejectedLogRecords = batch.Rejected, ErrorMessage = "Invalid log records" }
            }, cancellationToken)).WithSummary("接收日志").WithOtlpMetadata();

        group.MapPost("/traces", (HttpRequest request, OtlpReceiver receiver, CancellationToken cancellationToken) =>
            receiver.ExportAsync(request, ExportTraceServiceRequest.Parser, OtlpMapper.Traces, batch => new ExportTraceServiceResponse
            {
                PartialSuccess = batch.Rejected == 0 ? null : new ExportTracePartialSuccess { RejectedSpans = batch.Rejected, ErrorMessage = "Invalid spans" }
            }, cancellationToken)).WithSummary("接收链路节点").WithOtlpMetadata();

        group.MapPost("/metrics", (HttpRequest request, OtlpReceiver receiver, CancellationToken cancellationToken) =>
            receiver.ExportAsync(request, ExportMetricsServiceRequest.Parser, OtlpMapper.Metrics, batch => new ExportMetricsServiceResponse
            {
                PartialSuccess = batch.Rejected == 0 && batch.MissingMetricTypes == 0 ? null : new ExportMetricsPartialSuccess
                {
                    RejectedDataPoints = batch.Rejected,
                    ErrorMessage = batch.MissingMetricTypes == 0 ? "Invalid or unsupported metric data points" :
                        $"Skipped {batch.MissingMetricTypes} metrics without a data type." + (batch.Rejected > 0 ? " Invalid or unsupported data points were rejected." : "")
                }
            }, cancellationToken)).WithSummary("接收指标数据点").WithOtlpMetadata();

    }


    /// <summary>声明二进制请求和 OTLP 状态响应</summary>
    private static void WithOtlpMetadata(this RouteHandlerBuilder endpoint)
    {

        endpoint.AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Content = new Dictionary<string, IOpenApiMediaType>()
                {
                    [OtlpResult.ContentType] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } }
                }
            };
            return Task.CompletedTask;
        });
        foreach (var status in new[] { 200, 400, 401, 413, 415, 429, 500, 503 })
            endpoint.Produces<byte[]>(status, OtlpResult.ContentType);

    }

}