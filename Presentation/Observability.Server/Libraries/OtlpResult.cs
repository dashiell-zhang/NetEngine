using Google.Protobuf;
using Google.Rpc;

namespace Observability.Server.Libraries;

/// <summary>按 OTLP 规范返回对应信号的响应或 google.rpc.Status</summary>
internal sealed class OtlpResult(int statusCode, IMessage message) : IResult
{

    /// <summary>二进制 OTLP 的媒体类型</summary>
    public const string ContentType = "application/x-protobuf";


    /// <summary>创建仅包含公开错误信息的二进制响应</summary>
    public static OtlpResult Error(int statusCode, Code code, string message) => new(statusCode, new Status { Code = (int)code, Message = message });


    /// <summary>成功的空消息同样返回标准媒体类型</summary>
    public async Task ExecuteAsync(HttpContext httpContext)
    {

        var response = httpContext.Response;
        response.StatusCode = statusCode;
        response.ContentType = ContentType;
        if (statusCode is 429 or 503)
            response.Headers.RetryAfter = "1";
        var payload = message.ToByteArray();
        response.ContentLength = payload.Length;
        await response.Body.WriteAsync(payload, httpContext.RequestAborted);

    }

}