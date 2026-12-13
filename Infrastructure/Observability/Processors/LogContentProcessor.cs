using OpenTelemetry;
using OpenTelemetry.Logs;
using System.Text.RegularExpressions;

namespace Observability.Processors;

/// <summary>
/// 仅处理 OpenTelemetry 的日志副本，保留关联标识与消息模板，舍弃参数和异常正文
/// </summary>
internal sealed partial class LogContentProcessor : BaseProcessor<LogRecord>
{

    /// <summary>
    /// 避免导出包含请求摘要、参数快照或凭据的内容
    /// </summary>
    public override void OnEnd(LogRecord data)
    {

        var template = data.Attributes?.FirstOrDefault(pair => pair.Key == "{OriginalFormat}").Value as string;
        if (data.CategoryName is "ProxyRuntime" or "WebAPI.Core.Libraries.GlobalError"
            || string.IsNullOrWhiteSpace(template) || template.Length > 1024 || SensitiveContent().IsMatch(template))
            template = "[redacted]";

        var error = data.Exception?.GetType().FullName;
        data.Exception = null;
        data.Attributes = error is null ? [] : [new("error.type", error)];
        data.Body = template;
        if (data.FormattedMessage is not null)
            data.FormattedMessage = template;

    }


    /// <summary>
    /// 对已经拼接进模板的常见敏感内容进行额外过滤
    /// </summary>
    [GeneratedRegex(@"authorization|bearer\s|cookie|password|passwd|secret|token|api[-_ ]?key|connectionstring|请求体|密码|密钥|凭据|[?&]\w+=|[\r\n]|""\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SensitiveContent();

}
