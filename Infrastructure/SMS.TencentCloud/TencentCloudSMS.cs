using Microsoft.Extensions.Options;
using SMS.TencentCloud.Models;
using TencentCloud.Common;
using TencentCloud.Sms.V20190711;
using TencentCloud.Sms.V20190711.Models;

namespace SMS.TencentCloud;

/// <summary>
/// 通过腾讯云短信服务提交发送请求
/// </summary>
public class TencentCloudSMS(IOptionsMonitor<SMSSetting> config) : ISMS
{

    /// <summary>
    /// SDK AppId (非账号APPId)
    /// </summary>
    private readonly string appId = config.CurrentValue.AppId;


    /// <summary>
    /// 账号密钥ID
    /// </summary>
    private readonly string secretId = config.CurrentValue.SecretId;


    /// <summary>
    /// 账号密钥Key
    /// </summary>
    private readonly string secretKey = config.CurrentValue.SecretKey;


    /// <summary>
    /// 发送短信并检查接收号码对应的受理结果
    /// </summary>
    public async Task SendSMSAsync(string signName, string phone, string templateCode, Dictionary<string, string> templateParams)
    {

        Credential cred = new()
        {
            SecretId = secretId,
            SecretKey = secretKey
        };

        SmsClient client = new(cred, "ap-guangzhou");
        SendSmsRequest req = new()
        {
            SmsSdkAppid = appId,
            Sign = signName,
            PhoneNumberSet = ["+86" + phone],
            TemplateID = templateCode,
            TemplateParamSet = templateParams.Values.ToArray()
        };

        var response = await client.SendSms(req);
        if (response?.SendStatusSet is not [var status])
        {
            throw new InvalidOperationException("腾讯云短信提交失败，响应中缺少单个接收号码的发送状态");
        }

        var code = status?.Code;
        if (code != "Ok")
        {
            throw new InvalidOperationException($"腾讯云短信提交失败，平台状态码为 {code ?? "未返回"}");
        }

    }

}
