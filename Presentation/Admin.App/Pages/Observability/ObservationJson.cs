using System.Text.Json;

namespace Admin.App.Pages.Observability;

/// <summary>按接收端支持的深度读取观测详情中的结构化字段</summary>
internal static class ObservationJson
{

    private static readonly JsonSerializerOptions options = new() { WriteIndented = true, MaxDepth = 128 };


    /// <summary>读取属性或事件列表，无法解析时保留其他字段的展示</summary>
    internal static JsonElement? ReadArray(string json)
    {

        try
        {
            var data = JsonSerializer.Deserialize<JsonElement>(json, options);
            return data.ValueKind == JsonValueKind.Array ? data : null;
        }
        catch (JsonException)
        {
            return null;
        }

    }


    /// <summary>格式化结构化正文和元数据，超出支持深度时按原文展示</summary>
    internal static string Format(string json)
    {

        try { return JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(json, options), options); }
        catch (JsonException) { return json; }

    }

}