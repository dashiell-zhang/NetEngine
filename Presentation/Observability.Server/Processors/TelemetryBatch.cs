using Observability.Database.Persistence;
using Observability.Server.Models;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Resource.V1;
using System.Text.Json;

namespace Observability.Server.Processors;

/// <summary>限定单次导出的记录数和资源展开后的数据量</summary>
internal sealed class TelemetryBatch<TRecord>(ReceiverOptions options) where TRecord : TelemetryRecord
{

    private long expandedCharacters;
    private string? serviceName;
    private string? instanceId;
    private string? environment;
    private string resourceJson = "{}";
    private string scopeJson = "{}";
    private bool invalidResource;
    private bool invalidScope;


    /// <summary>准备一次提交的有效记录</summary>
    public List<TRecord> Records { get; } = [];


    /// <summary>无法接收的节点、日志或指标点数量</summary>
    public int Rejected { get; private set; }


    /// <summary>缺少数据类型而无法计算拒收点数的指标数量</summary>
    public int MissingMetricTypes { get; private set; }


    /// <summary>规范化用于筛选的名称，保留原始资源和实例标识</summary>
    public void SetResource(Resource? resource, string schemaUrl)
    {

        string? Attribute(string name) => resource?.Attributes.FirstOrDefault(item => item.Key == name)?.Value?.StringValue;
        string? FilterName(string name) => Attribute(name)?.Trim() is { Length: > 0 } value ? value : null;

        serviceName = FilterName("service.name");
        instanceId = Attribute("service.instance.id");
        environment = FilterName("deployment.environment.name") ?? FilterName("deployment.environment");
        resourceJson = OtlpValues.Metadata(resource, schemaUrl);
        invalidResource = InvalidJson(resourceJson) || serviceName?.Length > 256 || environment?.Length > 256;

    }


    /// <summary>保留采集库标识、版本和属性</summary>
    public void SetScope(InstrumentationScope? scope, string schemaUrl)
    {

        scopeJson = OtlpValues.Metadata(scope, schemaUrl);
        invalidScope = InvalidJson(scopeJson);

    }


    /// <summary>计入拒绝数据并限制整批规模</summary>
    public void Reject(int count = 1)
    {

        Rejected += count;
        CheckCapacity();

    }


    /// <summary>无类型指标占用批次容量，但不虚增被拒绝的数据点数</summary>
    public void SkipUntypedMetric()
    {

        MissingMetricTypes++;
        CheckCapacity();

    }


    /// <summary>补齐共享字段并限制同一资源在多行展开产生的写放大</summary>
    public void Add(TRecord record)
    {

        if (invalidResource || invalidScope || InvalidJson(record.Attributes) || InvalidRecord(record))
        {
            Reject();
            return;
        }

        record.ServiceName = serviceName;
        record.ServiceInstanceId = instanceId;
        record.Environment = environment;
        record.Resource = resourceJson;
        record.Scope = scopeJson;
        Records.Add(record);
        expandedCharacters += (long)resourceJson.Length + scopeJson.Length + record.Attributes.Length
            + (serviceName?.Length ?? 0) + (instanceId?.Length ?? 0) + (environment?.Length ?? 0);
        if (record is TelemetryMetric metric)
            expandedCharacters += (long)metric.Name.Length + metric.Unit.Length + metric.Description.Length;
        CheckCapacity();

    }


    /// <summary>排除 PostgreSQL 文本无法表示的零字符和过长的索引键</summary>
    private static bool InvalidRecord(TelemetryRecord record) => record switch
    {
        TelemetryLog log => log.EventName.Contains('\0') || log.SeverityText.Contains('\0') ||
            (log.BodyType == nameof(AnyValue.ValueOneofCase.StringValue) ? log.Body?.Contains('\0') == true : InvalidJson(log.Body)),
        TelemetrySpan span => span.Name.Contains('\0') || span.StatusMessage?.Contains('\0') == true || span.TraceState.Contains('\0') || InvalidJson(span.Events) || InvalidJson(span.Links),
        TelemetryMetric metric => metric.Name.Length > 256 || metric.Name.Contains('\0') || metric.Description.Contains('\0') || metric.Unit.Contains('\0') || InvalidJson(metric.Histogram),
        _ => false
    };


    /// <summary>拒收 JSONB 不支持的零字符和超出查询端读取深度的结构化字段</summary>
    private static bool InvalidJson(string? json)
    {

        if (json is null or "[]" or "{}") return false;
        if (json.Contains("\\u0000", StringComparison.Ordinal) && json.Replace("\\\\", "", StringComparison.Ordinal).Contains("\\u0000", StringComparison.Ordinal))
            return true;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 128 });
            return false;
        }
        catch (JsonException)
        {
            return true;
        }

    }


    /// <summary>超过上限时拒绝整批，不在写入中途截断</summary>
    private void CheckCapacity()
    {

        if (Records.Count + Rejected + MissingMetricTypes > options.MaxRecordsPerRequest || expandedCharacters > 8L * options.MaxRequestBodySize)
            throw new BadHttpRequestException("导出批次过大", StatusCodes.Status413PayloadTooLarge);

    }

}