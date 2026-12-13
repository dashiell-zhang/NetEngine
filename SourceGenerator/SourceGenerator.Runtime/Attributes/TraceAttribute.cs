using SourceGenerator.Runtime.Options;
using SourceGenerator.Runtime.Pipeline.Behaviors;

namespace SourceGenerator.Runtime.Attributes;

/// <summary>
/// 为代理方法创建业务链路节点，按特性顺序包裹后续行为
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class TraceAttribute : ProxyBehaviorAttribute<TraceBehavior, TraceOptions>
{

    /// <summary>
    /// 固定节点名称，留空时使用实现类型名和方法名
    /// </summary>
    public string? Name { get; set; }

}
