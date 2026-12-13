using Microsoft.CodeAnalysis;

namespace SourceGenerator.Core.AutoProxy;

/// <summary>
/// 表示无法在实际代理路径执行的行为特性
/// </summary>
internal readonly struct UnsupportedProxyBehaviorResult
{

    /// <summary>
    /// 行为所在方法
    /// </summary>
    public IMethodSymbol Method { get; }


    /// <summary>
    /// 代理行为特性
    /// </summary>
    public AttributeData Attribute { get; }


    /// <summary>
    /// 代理行为名称
    /// </summary>
    public string BehaviorName { get; }


    /// <summary>
    /// 不兼容原因
    /// </summary>
    public string Reason { get; }


    /// <summary>
    /// 创建不兼容代理行为检查结果
    /// </summary>
    /// <param name="method">行为所在方法</param>
    /// <param name="attribute">代理行为特性</param>
    /// <param name="behaviorName">代理行为名称</param>
    /// <param name="reason">不兼容原因</param>
    public UnsupportedProxyBehaviorResult(IMethodSymbol method, AttributeData attribute, string behaviorName, string reason)
    {

        Method = method;
        Attribute = attribute;
        BehaviorName = behaviorName;
        Reason = reason;

    }

}
