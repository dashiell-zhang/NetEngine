namespace Observability.Server.Models;

/// <summary>仅供接收宿主使用的写入认证及容量限制</summary>
public sealed class ReceiverOptions
{

    /// <summary>与采集端 X-Api-Key 相匹配的凭据</summary>
    public string ApiKey { get; set; } = "";


    /// <summary>压缩前后请求体分别允许的最大字节数</summary>
    public int MaxRequestBodySize { get; set; } = 16777216;


    /// <summary>单批最多允许的日志、节点或数据点数</summary>
    public int MaxRecordsPerRequest { get; set; } = 10000;


    /// <summary>接收至提交全过程的并发上限</summary>
    public int MaxConcurrentWrites { get; set; } = 8;


    /// <summary>在连接观测库之前校验必需配置</summary>
    public void Validate()
    {

        if (string.IsNullOrWhiteSpace(ApiKey) || ApiKey.Any(character => character is < '!' or > '~' or ','))
            throw new InvalidOperationException("请配置有效的 ObservabilityServer:ApiKey");

        if (MaxRequestBodySize <= 0 || MaxRecordsPerRequest <= 0 || MaxConcurrentWrites <= 0)
            throw new InvalidOperationException("观测接收端的请求大小、批次容量和并发上限必须为正数");

    }

}