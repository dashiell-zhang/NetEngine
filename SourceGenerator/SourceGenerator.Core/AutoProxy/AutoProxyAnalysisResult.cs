using Microsoft.CodeAnalysis;
using System.Collections.Generic;
using System.Linq;

namespace SourceGenerator.Core.AutoProxy;

/// <summary>
/// 保存目标类型一次性代理生成分析结果
/// </summary>
internal sealed class AutoProxyAnalysisResult
{

    /// <summary>
    /// 目标类型合法性检查结果
    /// </summary>
    public AutoProxyValidationResult Validation { get; }


    /// <summary>
    /// 需要生成派生重写的方法及其接口与实现行为
    /// </summary>
    public IReadOnlyList<(IMethodSymbol Method, IReadOnlyList<AttributeData> Behaviors)> EffectiveProxyMethods { get; }


    /// <summary>
    /// 接口与实现合并后的行为中是否包含业务追踪
    /// </summary>
    public bool HasTrace => EffectiveProxyMethods.Any(static item => item.Behaviors.Any(AutoProxyEligibility.IsTraceBehavior));


    /// <summary>
    /// 关闭追踪后是否仍有需要执行的代理行为
    /// </summary>
    public bool HasOtherBehaviors => EffectiveProxyMethods.Any(static item => item.Behaviors.Any(static attribute => !AutoProxyEligibility.IsTraceBehavior(attribute)));


    /// <summary>
    /// 包含引用参数的异步方法
    /// </summary>
    public IReadOnlyList<IMethodSymbol> UnsupportedAsyncByRefMethods { get; }


    /// <summary>
    /// 包含指针签名的方法
    /// </summary>
    public IReadOnlyList<IMethodSymbol> UnsupportedPointerMethods { get; }


    /// <summary>
    /// 包含引用结构返回值的方法
    /// </summary>
    public IReadOnlyList<IMethodSymbol> UnsupportedRefLikeReturnMethods { get; }


    /// <summary>
    /// 无法安全代理的接口默认实现方法
    /// </summary>
    public IReadOnlyList<IMethodSymbol> UnsupportedDefaultInterfaceMethods { get; }


    /// <summary>
    /// 无法在实际代理路径执行的行为特性
    /// </summary>
    public IReadOnlyList<UnsupportedProxyBehaviorResult> UnsupportedProxyBehaviors { get; }


    /// <summary>
    /// 是否能够生成完整可编译的代理
    /// </summary>
    public bool CanGenerate => Validation.CanGenerate
                               && UnsupportedAsyncByRefMethods.Count == 0
                               && UnsupportedPointerMethods.Count == 0
                               && UnsupportedRefLikeReturnMethods.Count == 0
                               && UnsupportedDefaultInterfaceMethods.Count == 0
                               && UnsupportedProxyBehaviors.Count == 0;


    /// <summary>
    /// 使用非法目标类型检查结果创建空分析结果
    /// </summary>
    /// <param name="validation">目标类型合法性检查结果</param>
    public AutoProxyAnalysisResult(AutoProxyValidationResult validation)
    {

        Validation = validation;
        EffectiveProxyMethods = System.Array.Empty<(IMethodSymbol, IReadOnlyList<AttributeData>)>();
        UnsupportedAsyncByRefMethods = System.Array.Empty<IMethodSymbol>();
        UnsupportedPointerMethods = System.Array.Empty<IMethodSymbol>();
        UnsupportedRefLikeReturnMethods = System.Array.Empty<IMethodSymbol>();
        UnsupportedDefaultInterfaceMethods = System.Array.Empty<IMethodSymbol>();
        UnsupportedProxyBehaviors = System.Array.Empty<UnsupportedProxyBehaviorResult>();

    }


    /// <summary>
    /// 使用目标类型及方法分析结果创建完整分析结果
    /// </summary>
    /// <param name="validation">目标类型合法性检查结果</param>
    /// <param name="effectiveProxyMethods">需要生成派生重写的方法及其接口与实现行为</param>
    /// <param name="unsupportedAsyncByRefMethods">包含引用参数的异步方法</param>
    /// <param name="unsupportedPointerMethods">包含指针签名的方法</param>
    /// <param name="unsupportedRefLikeReturnMethods">包含引用结构返回值的方法</param>
    /// <param name="unsupportedDefaultInterfaceMethods">无法安全代理的接口默认实现方法</param>
    /// <param name="unsupportedProxyBehaviors">无法在实际代理路径执行的行为特性</param>
    public AutoProxyAnalysisResult(AutoProxyValidationResult validation, IReadOnlyList<(IMethodSymbol Method, IReadOnlyList<AttributeData> Behaviors)> effectiveProxyMethods, IReadOnlyList<IMethodSymbol> unsupportedAsyncByRefMethods, IReadOnlyList<IMethodSymbol> unsupportedPointerMethods, IReadOnlyList<IMethodSymbol> unsupportedRefLikeReturnMethods, IReadOnlyList<IMethodSymbol> unsupportedDefaultInterfaceMethods, IReadOnlyList<UnsupportedProxyBehaviorResult> unsupportedProxyBehaviors)
    {

        Validation = validation;
        EffectiveProxyMethods = effectiveProxyMethods;
        UnsupportedAsyncByRefMethods = unsupportedAsyncByRefMethods;
        UnsupportedPointerMethods = unsupportedPointerMethods;
        UnsupportedRefLikeReturnMethods = unsupportedRefLikeReturnMethods;
        UnsupportedDefaultInterfaceMethods = unsupportedDefaultInterfaceMethods;
        UnsupportedProxyBehaviors = unsupportedProxyBehaviors;

    }

}
