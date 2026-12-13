using OpenTelemetry.Exporter;

namespace Observability.Models;

/// <summary>
/// OTLP 接收端的协议、地址及请求参数
/// </summary>
public sealed class OtlpOptions
{

    /// <summary>
    /// 启用任一观测信号时必填的接收端基础地址，HTTP 各信号的路径由框架添加
    /// </summary>
    public string Endpoint { get; set; } = "";


    /// <summary>
    /// OTLP 传输协议
    /// </summary>
    public OtlpExportProtocol Protocol { get; set; } = OtlpExportProtocol.Grpc;


    /// <summary>
    /// 按部署环境注入的请求头
    /// </summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);


    /// <summary>
    /// 单次导出请求超时毫秒数
    /// </summary>
    public int TimeoutMilliseconds { get; set; } = 10000;

}
