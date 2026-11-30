namespace SMS;
public interface ISMS
{


    /// <summary>
    /// 提交短信发送请求，平台受理后完成，调用失败或平台拒绝时抛出异常
    /// </summary>
    /// <param name="signName">签名</param>
    /// <param name="phone">接收方手机号</param>
    /// <param name="templateCode">模板编号</param>
    /// <param name="templateParams">模板参数</param>
    Task SendSMSAsync(string signName, string phone, string templateCode, Dictionary<string, string> templateParams);

}
