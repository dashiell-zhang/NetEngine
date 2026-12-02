namespace Application.Model.Message;

/// <summary>
/// 短信发送参数及验证码的有效期
/// </summary>
public class SendSMSDto
{

    /// <summary>
    /// 短信签名
    /// </summary>
    public string SignName { get; set; }


    /// <summary>
    /// 手机号
    /// </summary>
    public string Phone { get; set; }


    /// <summary>
    /// 模板编号
    /// </summary>
    public string TemplateCode { get; set; }


    /// <summary>
    /// 模板参数
    /// </summary>
    public Dictionary<string, string> TemplateParams { get; set; }


    /// <summary>
    /// 验证码的绝对到期时刻，普通通知短信留空
    /// </summary>
    public DateTimeOffset? VerifyCodeExpiresAt { get; set; }


    /// <summary>
    /// 判断验证码是否已到期
    /// </summary>
    public bool IsVerifyCodeExpired(DateTimeOffset now) => VerifyCodeExpiresAt <= now;

}
