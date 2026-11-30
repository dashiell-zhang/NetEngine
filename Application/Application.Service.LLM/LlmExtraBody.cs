using Common;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Application.Service.LLM;

/// <summary>
/// 读取聊天应用的额外请求参数，校验每个对象内的字段名唯一
/// </summary>
internal static class LlmExtraBody
{

    /// <summary>
    /// 解析应用配置中的额外请求参数
    /// </summary>
    internal static Dictionary<string, JsonNode>? Parse(string? json)
    {

        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return Read(JsonElement.Parse(json));
        }
        catch (JsonException ex)
        {
            throw new CustomException("ExtraBodyJson 不是合法的 JSON", ex);
        }

    }


    /// <summary>
    /// 检查 JSON 对象并提取需要透传的根字段
    /// </summary>
    internal static Dictionary<string, JsonNode>? Read(JsonElement root)
    {

        if (root.ValueKind != JsonValueKind.Object)
            throw new CustomException("ExtraBodyJson 必须是 JSON 对象");

        CheckDuplicateFields(root);
        Dictionary<string, JsonNode> fields = new(StringComparer.Ordinal);
        foreach (var field in root.EnumerateObject())
        {
            if (!string.IsNullOrWhiteSpace(field.Name) && field.Value.ValueKind != JsonValueKind.Null)
                fields.Add(field.Name, field.Value.Deserialize<JsonNode>()!);
        }

        return fields.Count == 0 ? null : fields;

    }


    /// <summary>
    /// 按对象分别检查重名字段，包括数组中的对象
    /// </summary>
    private static void CheckDuplicateFields(JsonElement value)
    {

        if (value.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (var field in value.EnumerateObject())
            {
                if (!names.Add(field.Name))
                    throw new CustomException($"ExtraBodyJson 中的字段“{field.Name}”重复，请只保留一个值");

                CheckDuplicateFields(field.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                CheckDuplicateFields(item);
        }

    }

}
