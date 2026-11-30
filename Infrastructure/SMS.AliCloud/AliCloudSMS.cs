using AlibabaCloud.OpenApiClient.Models;
using AlibabaCloud.SDK.Dysmsapi20170525;
using AlibabaCloud.SDK.Dysmsapi20170525.Models;
using Common;
using Microsoft.Extensions.Options;
using SMS.AliCloud.Models;

namespace SMS.AliCloud;

/// <summary>
/// 通过阿里云短信服务提交发送请求
/// </summary>
public class AliCloudSMS(IOptionsMonitor<SMSSetting> config) : ISMS
{


    private readonly string accessKeyId = config.CurrentValue.AccessKeyId;


    private readonly string accessKeySecret = config.CurrentValue.AccessKeySecret;



    /// <summary>
    /// 发送短信并检查阿里云受理结果
    /// </summary>
    public async Task SendSMSAsync(string signName, string phone, string templateCode, Dictionary<string, string> templateParams)
    {

        string templateParamsJson = JsonHelper.ObjectToJson(templateParams);

        Config config = new()
        {
            AccessKeyId = accessKeyId,
            AccessKeySecret = accessKeySecret,
            Endpoint = "dysmsapi.aliyuncs.com"
        };

        Client client = new(config);
        SendSmsRequest sendSmsRequest = new()
        {
            PhoneNumbers = phone,
            SignName = signName,
            TemplateCode = templateCode,
            TemplateParam = templateParamsJson
        };

        var response = await client.SendSmsAsync(sendSmsRequest);
        var code = response?.Body?.Code;
        if (code != "OK")
        {
            throw new InvalidOperationException($"阿里云短信提交失败，平台状态码为 {code ?? "未返回"}");
        }

    }

}
