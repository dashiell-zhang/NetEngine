using System.Diagnostics;

namespace Observability.Core.Tracing;

/// <summary>
/// 在队列与广播中传递 W3C 链路上下文，不携带业务参数或 Baggage
/// </summary>
public static class W3CTraceContext
{

    /// <summary>
    /// 提取生产节点的标识与可选状态，未采样节点同样保留传播关系
    /// </summary>
    public static bool TryGet(Activity? activity, out string traceParent, out string? traceState)
    {

        if (activity is { IdFormat: ActivityIdFormat.W3C, Id: { Length: <= 256 } id })
        {
            traceParent = id;
            traceState = ValidateState(activity.TraceStateString);
            return true;
        }

        traceParent = "";
        traceState = null;
        return false;

    }


    /// <summary>
    /// 将消息中的父节点解析为远程来源，状态无效时只舍弃状态
    /// </summary>
    public static ActivityContext Parse(string? traceParent, string? traceState)
    {

        // ActivityContext.TryParse 按固定位置读取标识，需要额外校验字段分隔符
        if (traceParent is not { Length: >= 55 and <= 256 }
            || traceParent[2] != '-' || traceParent[35] != '-' || traceParent[52] != '-'
            || (traceParent.Length > 55 && traceParent[55] != '-'))
        {
            return default;
        }

        return ActivityContext.TryParse(traceParent, ValidateState(traceState), isRemote: true, out var parent) ? parent : default;

    }


    /// <summary>
    /// 校验 tracestate 的成员数量、键唯一性和可打印字符范围
    /// </summary>
    private static string? ValidateState(string? state)
    {

        if (state is not { Length: > 0 and <= 512 })
        {
            return null;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var members = state.AsSpan();
        int count = 0;
        foreach (var range in members.Split(','))
        {
            if (++count > 32)
            {
                return null;
            }

            var member = members[range].Trim(" \t");
            if (member.IsEmpty)
            {
                continue;
            }

            int separator = member.IndexOf('=');
            if (separator is < 1 or > 256 || !IsValidKey(member[..separator]) || !keys.Add(member[..separator].ToString()))
            {
                return null;
            }

            var value = member[(separator + 1)..];
            if (value.Length is < 1 or > 256 || value.ContainsAnyExceptInRange(' ', '~') || value.Contains('='))
            {
                return null;
            }
        }

        return keys.Count > 0 ? state : null;

    }


    /// <summary>
    /// 校验普通键以及租户标识和系统标识组成的多租户键
    /// </summary>
    private static bool IsValidKey(ReadOnlySpan<char> key)
    {

        const string allowed = "abcdefghijklmnopqrstuvwxyz0123456789_-*/";
        int at = key.IndexOf('@');
        if (at < 0)
        {
            return char.IsAsciiLetterLower(key[0]) && !key.ContainsAnyExcept(allowed);
        }

        var system = key[(at + 1)..];
        return at is >= 1 and <= 241 && system.Length is >= 1 and <= 14
            && char.IsAsciiLetterOrDigit(key[0]) && char.IsAsciiLetterLower(system[0])
            && !key[..at].ContainsAnyExcept(allowed) && !system.ContainsAnyExcept(allowed);

    }

}
