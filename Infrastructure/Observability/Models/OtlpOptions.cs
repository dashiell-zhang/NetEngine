using OpenTelemetry.Exporter;

namespace Observability.Models;

/// <summary>
/// OTLP 接收端的协议、地址及请求参数
/// </summary>
public sealed class OtlpOptions
{

    /// <summary>
    /// 默认使用本机 NetEngine 接收端，HTTP 各信号的路径由框架添加
    /// </summary>
    public string Endpoint { get; set; } = "http://127.0.0.1:4318";


    /// <summary>
    /// 默认使用 NetEngine 接收端支持的 HTTP 二进制 Protobuf 协议
    /// </summary>
    public OtlpExportProtocol Protocol { get; set; } = OtlpExportProtocol.HttpProtobuf;


    /// <summary>
    /// 按部署环境注入的请求头
    /// </summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);


    /// <summary>
    /// 单次导出请求超时毫秒数
    /// </summary>
    public int TimeoutMilliseconds { get; set; } = 10000;

}
