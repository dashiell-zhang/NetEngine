using System.Text.RegularExpressions;

namespace Application.Model.LLM;

/// <summary>
/// 识别聊天和决策模板的参数名并校验大小写冲突
/// </summary>
public static partial class LlmTemplateParameters
{

    /// <summary>
    /// 匹配文本参数、必填标记和参数说明
    /// </summary>
    [GeneratedRegex(@"\{\{\s*(?<required>\*)?\s*(?<key>[^{}|\s]+)\s*(?:\|\s*(?<comment>[^{}]*?))?\s*\}\}")]
    public static partial Regex PlaceholderPattern();


    /// <summary>
    /// 读取所有占位符并合并相同拼写的必填标记
    /// </summary>
    public static Dictionary<string, bool> Read(IEnumerable<string?> templates)
    {

        Dictionary<string, bool> names = new(StringComparer.Ordinal);
        foreach (var template in templates)
        {
            foreach (Match match in PlaceholderPattern().Matches(template ?? string.Empty))
            {
                var name = match.Groups["key"].Value;
                if (match.Groups["required"].Success)
                    names[name] = true;
                else
                    names.TryAdd(name, false);
            }
        }
        return names;

    }


    /// <summary>
    /// 返回第一对仅大小写不同的参数名对应的错误信息
    /// </summary>
    public static string? FindNameConflict(IEnumerable<string> names)
    {

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (!seen.Add(name) && seen.TryGetValue(name, out var previous) && previous != name)
                return $"参数名“{previous}”和“{name}”仅大小写不同，请统一拼写";
        }
        return null;

    }

}
