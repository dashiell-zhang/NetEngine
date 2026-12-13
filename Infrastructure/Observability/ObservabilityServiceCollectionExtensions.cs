using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Observability.Models;
using Observability.Processors;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using System.Diagnostics;
using System.Reflection;

namespace Observability;

/// <summary>
/// 根据当前宿主的配置分别建立链路、指标和日志管道
/// </summary>
public static class ObservabilityServiceCollectionExtensions
{

    /// <summary>
    /// 返回启动时确定的配置，供宿主选择对应的服务代理、任务和事件实现
    /// </summary>
    public static OpenTelemetryOptions AddNetEngineOpenTelemetry(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {

        var section = configuration.GetSection("OpenTelemetry");
        var options = new OpenTelemetryOptions();
        if (!section.GetValue<bool>("Enabled"))
            return options;

        BindSignal(section.GetSection("Tracing"), options.Tracing);
        BindSignal(section.GetSection("Metrics"), options.Metrics);
        BindSignal(section.GetSection("Logs"), options.Logs);
        if (!options.Tracing.Enabled && !options.Metrics.Enabled && !options.Logs.Enabled)
            return options;

        options.Enabled = true;
        options.ServiceName = section["ServiceName"] ?? options.ServiceName;
        var serviceNamespace = section["ServiceNamespace"];
        options.ServiceNamespace = string.IsNullOrWhiteSpace(serviceNamespace) ? null : serviceNamespace;
        options.ServiceVersion = section["ServiceVersion"];
        section.GetSection("Otlp").Bind(options.Otlp);
        Validate(options);
        var version = string.IsNullOrWhiteSpace(options.ServiceVersion)
            ? Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
            : options.ServiceVersion;
        var instance = Guid.NewGuid().ToString("N");
        var builder = services.AddOpenTelemetry().ConfigureResource(resource => resource
            .AddService(options.ServiceName, options.ServiceNamespace, version, serviceInstanceId: instance)
            .AddAttributes([new("deployment.environment.name", environment.EnvironmentName)]));

        if (options.Tracing.Enabled)
            builder.WithTracing(tracing => ConfigureTracing(tracing, options.Tracing, options.Otlp));

        if (options.Metrics.Enabled)
            builder.WithMetrics(metrics => ConfigureMetrics(metrics, options.Metrics, options.Otlp));

        if (options.Logs.Enabled)
            services.AddLogging(logging => ConfigureLogs(logging, options.Logs, options.Otlp));

        return options;

    }


    /// <summary>
    /// 关闭的信号只读取开关，避免其未使用的参数影响其他信号启动
    /// </summary>
    private static void BindSignal(IConfigurationSection section, CollectionOptions options)
    {

        options.Enabled = section.GetValue("Enabled", options.Enabled);
        if (options.Enabled)
            section.Bind(options);

    }


    /// <summary>
    /// 只订阅启用的活动源，按父节点策略保留上游的采样决定
    /// </summary>
    private static void ConfigureTracing(TracerProviderBuilder builder, TracingOptions options, OtlpOptions otlp)
    {

        var ratio = new TraceIdRatioBasedSampler(options.Sampling.Ratio);
        builder.SetSampler(options.Sampling.Type == "ParentBasedTraceIdRatio" ? new ParentBasedSampler(ratio) : ratio);
        if (options.HttpClient.Enabled)
            builder.AddHttpClientInstrumentation();

        if (options.PostgreSql.Enabled)
            builder.AddNpgsql();

        if (options.BusinessMethod.Enabled)
            builder.AddSource("NetEngine.Business");

        if (options.QueueTask.Enabled || options.ScheduleTask.Enabled)
            builder.AddSource("NetEngine.Tasks");

        if (options.EventBus.Enabled)
            builder.AddSource("NetEngine.EventBus");

        builder.AddProcessor(new TraceContentProcessor(options.PostgreSql));
        builder.AddOtlpExporter(exporter =>
        {
            ConfigureExporter(exporter, otlp, "traces");
            exporter.ExportProcessorType = ExportProcessorType.Batch;
            ApplyBatch(exporter.BatchExportProcessorOptions, options.Batch);
        });

    }


    /// <summary>
    /// 订阅框架已有的 Meter，不在连接池或网络指标中导出连接配置及动态主机地址
    /// </summary>
    private static void ConfigureMetrics(MeterProviderBuilder builder, MetricsOptions options, OtlpOptions otlp)
    {

        if (options.Runtime)
            builder.AddMeter("System.Runtime");

        if (options.HttpClient)
            builder.AddMeter("System.Net.Http");

        if (options.PostgreSql)
            builder.AddNpgsqlInstrumentation();

        if (options.DatabaseLogger)
            builder.AddMeter("Logger.Database");

        if (options.LocalFileLogger)
            builder.AddMeter("Logger.LocalFile");

        if (options.QueueTask || options.ScheduleTask)
            builder.AddMeter("NetEngine.Tasks");

        builder.AddView(instrument => instrument.Meter.Name is "Npgsql" or "System.Net.Http"
            ? new MetricStreamConfiguration { ExcludedTagKeys = ["db.client.connection.pool.name", "pool.name", "server.address", "network.peer.address"] }
            : null);
        builder.AddOtlpExporter((exporter, reader) =>
        {
            ConfigureExporter(exporter, otlp, "metrics");
            reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = options.ExportIntervalMilliseconds;
        });

    }


    /// <summary>
    /// 追加独立日志通道，保留宿主原有的日志提供程序及其过滤级别
    /// </summary>
    private static void ConfigureLogs(ILoggingBuilder logging, LogOptions options, OtlpOptions otlp)
    {

        logging.AddOpenTelemetry(logger =>
        {
            logger.IncludeFormattedMessage = options.IncludeFormattedMessage;
            logger.IncludeScopes = options.IncludeScopes;
            logger.ParseStateValues = options.ParseStateValues;
            logger.AddProcessor(new LogContentProcessor());
            logger.AddOtlpExporter((exporter, processor) =>
            {
                ConfigureExporter(exporter, otlp, "logs");
                processor.ExportProcessorType = ExportProcessorType.Batch;
                ApplyBatch(processor.BatchExportProcessorOptions, options.Batch);
            });
        });

    }


    /// <summary>
    /// 将框架批次参数映射到 SDK 自有的处理器选项
    /// </summary>
    private static void ApplyBatch<T>(BatchExportProcessorOptions<T> processor, ExportBatchOptions options) where T : class
    {

        processor.MaxQueueSize = options.MaxQueueSize;
        processor.MaxExportBatchSize = options.MaxExportBatchSize;
        processor.ScheduledDelayMilliseconds = options.ScheduledDelayMilliseconds;
        processor.ExporterTimeoutMilliseconds = options.ExportTimeoutMilliseconds;

    }


    /// <summary>
    /// 使用同一基础地址，HTTP 模式为每个信号拼接对应的标准路径
    /// </summary>
    private static void ConfigureExporter(OtlpExporterOptions exporter, OtlpOptions options, string signal)
    {

        exporter.Protocol = options.Protocol;
        exporter.Endpoint = new Uri(options.Protocol == OtlpExportProtocol.HttpProtobuf
            ? $"{options.Endpoint.TrimEnd('/')}/v1/{signal}" : options.Endpoint);
        exporter.TimeoutMilliseconds = options.TimeoutMilliseconds;
        exporter.Headers = string.Join(',', options.Headers.Select(header => $"{header.Key}={header.Value}"));

    }


    /// <summary>
    /// 校验已启用信号的配置，不尝试连接远端，也不在错误中引用头部的值
    /// </summary>
    private static void Validate(OpenTelemetryOptions options)
    {

        if (string.IsNullOrWhiteSpace(options.ServiceName))
            throw new InvalidOperationException("启用观测信号时必须配置 OpenTelemetry:ServiceName");

        var otlp = options.Otlp;
        if (string.IsNullOrWhiteSpace(otlp.Endpoint))
            throw new InvalidOperationException("启用观测信号时必须配置 OpenTelemetry:Otlp:Endpoint");

        if (!Uri.TryCreate(otlp.Endpoint, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")
            || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0
            || url.AbsolutePath.TrimEnd('/').EndsWith("/v1/traces", StringComparison.OrdinalIgnoreCase)
            || url.AbsolutePath.TrimEnd('/').EndsWith("/v1/logs", StringComparison.OrdinalIgnoreCase)
            || url.AbsolutePath.TrimEnd('/').EndsWith("/v1/metrics", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("OpenTelemetry:Otlp:Endpoint 必须为不含凭据、参数和信号路径的 HTTP 或 HTTPS 基础地址");

        if (!Enum.IsDefined(otlp.Protocol) || otlp.TimeoutMilliseconds <= 0)
            throw new InvalidOperationException("OpenTelemetry:Otlp:Protocol 无效或 TimeoutMilliseconds 不为正数");

        if (otlp.Headers.Any(t => string.IsNullOrWhiteSpace(t.Key) || t.Key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')
            || string.IsNullOrWhiteSpace(t.Value) || t.Value.IndexOfAny(['\r', '\n', ',']) >= 0))
            throw new InvalidOperationException("OpenTelemetry:Otlp:Headers 包含无效的请求头");

        if (options.Tracing.Enabled)
        {
            var sampling = options.Tracing.Sampling;
            if (sampling.Type is not ("ParentBasedTraceIdRatio" or "TraceIdRatio") || !double.IsFinite(sampling.Ratio) || sampling.Ratio is < 0 or > 1)
                throw new InvalidOperationException("OpenTelemetry:Tracing:Sampling 的 Type 或 Ratio 无效");

            ValidateBatch(options.Tracing.Batch, "Tracing");
        }

        if (options.Metrics.Enabled && options.Metrics.ExportIntervalMilliseconds <= 0)
            throw new InvalidOperationException("OpenTelemetry:Metrics:ExportIntervalMilliseconds 必须为正数");

        if (options.Logs.Enabled)
            ValidateBatch(options.Logs.Batch, "Logs");

    }


    /// <summary>
    /// 防止批次超过缓冲区上限和无效的时间间隔
    /// </summary>
    private static void ValidateBatch(ExportBatchOptions batch, string signal)
    {

        if (batch.MaxExportBatchSize <= 0 || batch.MaxExportBatchSize > batch.MaxQueueSize
            || batch.ScheduledDelayMilliseconds <= 0 || batch.ExportTimeoutMilliseconds <= 0)
            throw new InvalidOperationException($"OpenTelemetry:{signal}:Batch 的容量和时间必须为正数，批次不能超过队列容量");

    }

}
