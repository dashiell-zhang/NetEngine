using Application.Model.LLM;
using Common;

namespace Application.Service.LLM;

/// <summary>
/// 统一聊天应用保存、草稿测试与正式调用的模板规则
/// </summary>
internal static class LlmChatTemplate
{

    /// <summary>
    /// 校验模板参数名，调用时同时检查实参和必填值
    /// </summary>
    internal static void Validate(string? systemPrompt, string? userPrompt, IReadOnlyDictionary<string, string>? parameters = null)
    {

        var placeholders = LlmTemplateParameters.Read([systemPrompt, userPrompt]);
        if (LlmTemplateParameters.FindNameConflict(placeholders.Keys) is string templateError)
            throw new CustomException(templateError);

        if (parameters == null)
            return;

        if (LlmTemplateParameters.FindNameConflict(parameters.Keys) is string argumentError)
            throw new CustomException(argumentError);

        var missing = placeholders.Where(p => p.Value && (!parameters.TryGetValue(p.Key, out var value) || string.IsNullOrWhiteSpace(value))).Select(p => p.Key).ToList();
        if (missing.Count > 0)
            throw new CustomException("必传参数未填写: " + string.Join("、", missing));

    }


    /// <summary>
    /// 替换已提供的参数并保留未提供的可选占位符
    /// </summary>
    internal static string Render(string? template, IReadOnlyDictionary<string, string> parameters)
        => string.IsNullOrWhiteSpace(template) ? string.Empty : LlmTemplateParameters.PlaceholderPattern().Replace(template,
            match => parameters.TryGetValue(match.Groups["key"].Value, out var value) ? value ?? string.Empty : match.Value);

}
