namespace SourceGenerator.Core.AutoProxy;

/// <summary>
/// 表示 AutoProxy 目标类型合法性检查结果
/// </summary>
internal readonly struct AutoProxyValidationResult
{

    /// <summary>
    /// 是否可以生成代理
    /// </summary>
    public bool CanGenerate { get; }


    /// <summary>
    /// 不能生成代理时的原因
    /// </summary>
    public string? Reason { get; }


    /// <summary>
    /// 使用合法性状态和失败原因创建检查结果
    /// </summary>
    /// <param name="canGenerate">是否可以生成代理</param>
    /// <param name="reason">不能生成代理时的原因</param>
    private AutoProxyValidationResult(bool canGenerate, string? reason)
    {

        CanGenerate = canGenerate;
        Reason = reason;

    }


    /// <summary>
    /// 创建合法检查结果
    /// </summary>
    /// <returns>合法检查结果</returns>
    public static AutoProxyValidationResult Valid()
        => new(true, null);


    /// <summary>
    /// 创建非法检查结果
    /// </summary>
    /// <param name="reason">不能生成代理时的原因</param>
    /// <returns>非法检查结果</returns>
    public static AutoProxyValidationResult Invalid(string reason)
        => new(false, reason);

}
