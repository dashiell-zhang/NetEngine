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
using System.Diagnostics.Metrics;
using System.Reflection;

namespace Observability;

/// <summary>
/// 根据当前宿主的配置建立链路、指标和日志管道，默认按增量导出单调计数器与直方图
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
        Validate(options, environment.EnvironmentName);
        var version = string.IsNullOrWhiteSpace(options.ServiceVersion)
            ? Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
            : options.ServiceVersion;
        var instance = Guid.NewGuid().ToString("N");
        var machineName = Environment.MachineName;
        var builder = services.AddOpenTelemetry().ConfigureResource(resource => resource
            .AddService(options.ServiceName, options.ServiceNamespace, version, serviceInstanceId: instance)
            .AddAttributes([new("deployment.environment.name", environment.EnvironmentName), new("host.name", machineName)]));

        if (options.Tracing.Enabled)
            builder.WithTracing(tracing => ConfigureTracing(tracing, options.Tracing, options.Otlp, environment.IsDevelopment()));

        if (options.Metrics.Enabled)
        {
            if (options.Metrics.HttpClient)
                ConfigureExporterMeters(services, configuration);

            // 新出现的状态码等标签组合也应计入首个上报周期
            if (string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE"]))
                services.Configure<MetricReaderOptions>(reader => reader.TemporalityPreference = MetricReaderTemporalityPreference.Delta);

            builder.WithMetrics(metrics => ConfigureMetrics(metrics, options.Metrics, options.Otlp));
        }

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
    private static void ConfigureTracing(TracerProviderBuilder builder, TracingOptions options, OtlpOptions otlp, bool development)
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

        builder.AddProcessor(new TraceContentProcessor(options.PostgreSql, development));
        builder.AddOtlpExporter(exporter =>
        {
            ConfigureExporter(exporter, otlp, "traces");
            exporter.ExportProcessorType = ExportProcessorType.Batch;
            ApplyBatch(exporter.BatchExportProcessorOptions, options.Batch);
        });

    }


    /// <summary>
    /// 隔离 HTTP 和 gRPC 导出客户端的指标，自定义证书仍交给 SDK 加载
    /// </summary>
    private static void ConfigureExporterMeters(IServiceCollection services, IConfiguration configuration)
    {

        if (!string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_CERTIFICATE"]) ||
            !string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_CLIENT_CERTIFICATE"]) ||
            !string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_CLIENT_KEY"]))
            return;

        services.AddSingleton<OtlpHttpMeterFactory>();
        services.AddOptions<OtlpExporterOptions>().Configure<OtlpHttpMeterFactory>((exporter, factory) =>
        {
            exporter.HttpClientFactory = () => new HttpClient(new HttpClientHandler { MeterFactory = factory, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromMilliseconds(exporter.TimeoutMilliseconds),
                MaxResponseContentBufferSize = exporter.MaxResponseSizeBytes
            };
        });

    }


    /// <summary>
    /// 订阅框架已有的 Meter，排除导出请求以及连接配置和动态主机地址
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

        builder.AddView(instrument =>
        {
            if (instrument.Meter.Scope is OtlpHttpMeterFactory)
                return MetricStreamConfiguration.Drop;

            return instrument.Meter.Name is "Npgsql" or "System.Net.Http"
                ? new MetricStreamConfiguration { ExcludedTagKeys = ["db.client.connection.pool.name", "pool.name", "server.address", "network.peer.address"] }
                : null;
        });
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
    /// 按信号设置导出地址，编码请求头原值以便 SDK 解码后保持不变
    /// </summary>
    private static void ConfigureExporter(OtlpExporterOptions exporter, OtlpOptions options, string signal)
    {

        exporter.Protocol = options.Protocol;
        exporter.Endpoint = new Uri(options.Protocol == OtlpExportProtocol.HttpProtobuf
            ? $"{options.Endpoint.TrimEnd('/')}/v1/{signal}" : options.Endpoint);
        exporter.TimeoutMilliseconds = options.TimeoutMilliseconds;
        exporter.Headers = string.Join(',', options.Headers.Select(header => $"{header.Key}={Uri.EscapeDataString(header.Value)}"));

    }


    /// <summary>
    /// 校验采集资源名称和已启用信号的配置，不在错误中引用头部的值
    /// </summary>
    private static void Validate(OpenTelemetryOptions options, string environmentName)
    {

        if (string.IsNullOrWhiteSpace(options.ServiceName))
            throw new InvalidOperationException("启用观测信号时必须配置 OpenTelemetry:ServiceName");
        if (options.ServiceName.Trim().Length > 256)
            throw new InvalidOperationException("OpenTelemetry:ServiceName 去除首尾空白后不能超过 256 个 UTF-16 代码单元");
        if (environmentName.Trim().Length > 256)
            throw new InvalidOperationException("宿主环境名 EnvironmentName 去除首尾空白后不能超过 256 个 UTF-16 代码单元");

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


    /// <summary>三个导出客户端共用独立的 HTTP 指标作用域，随宿主释放</summary>
    private sealed class OtlpHttpMeterFactory : IMeterFactory
    {

        private readonly Meter meter;


        /// <summary>以工厂实例标识导出流量，不依赖上报地址和协议</summary>
        public OtlpHttpMeterFactory()
        {

            meter = new Meter(new MeterOptions("System.Net.Http") { Scope = this });

        }


        /// <summary>复用导出客户端专用的 HTTP 计量器</summary>
        public Meter Create(MeterOptions options) => meter;


        /// <summary>停止导出客户端指标发布</summary>
        public void Dispose() => meter.Dispose();

    }

}
