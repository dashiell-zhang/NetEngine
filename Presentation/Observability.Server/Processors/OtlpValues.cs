using Google.Protobuf;
using System.Globalization;

namespace Observability.Server.Processors;

/// <summary>转换 OTLP 时间、二进制标识和保留类型的动态属性</summary>
internal static class OtlpValues
{

    /// <summary>保留缺失语义，避免把未设置的时间当成 1970 年</summary>
    public static DateTimeOffset? Timestamp(ulong nanoseconds) => nanoseconds == 0 ? null : DateTimeOffset.UnixEpoch.AddTicks((long)(nanoseconds / 100));


    /// <summary>仅接受固定字节长度且不全为零的标识</summary>
    public static string? Identifier(ByteString bytes, int size) => bytes.Length == size && bytes.Span.ContainsAnyExcept((byte)0) ? Convert.ToHexStringLower(bytes.Span) : null;


    /// <summary>资源和范围的模式地址由外层消息单独提供</summary>
    public static string Metadata(IMessage? value, string schemaUrl) => Json(new Dictionary<string, object?> { ["schemaUrl"] = schemaUrl, ["data"] = value });


    /// <summary>按 Protobuf JSON 表示保存嵌套值、字节串和 64 位整数</summary>
    public static string Json(object value)
    {

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        JsonFormatter.Default.WriteValue(output, value);
        return output.ToString();

    }

}