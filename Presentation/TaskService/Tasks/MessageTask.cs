using Application.Model.Message;
using Application.Interface;
using TaskService.Core;
using TaskService.Core.QueueTask;

namespace TaskService.Tasks;

/// <summary>
/// 将消息队列任务转交给应用服务
/// </summary>
public class MessageTask(IMessageService messageService, ISmsService smsService, IAuthorizeService authorizeService) : TaskBase
{

    /// <summary>
    /// 在短信提交期限内调用发送服务
    /// </summary>
    [QueueTask(Name = "MessageTask.SendSMS", Semaphore = 1)]
    public async Task SendSMS(SendSMSDto sendSMS)
    {

        if (sendSMS.VerifyCodeExpiresAt.HasValue && !await authorizeService.CanSendSMSVerifyCodeAsync(sendSMS))
        {
            throw new NonRetryableQueueTaskException("短信验证码已失效，已停止发送");
        }
        await smsService.SendSMSAsync(sendSMS);

    }


    /// <summary>
    /// 执行邮件发送任务
    /// </summary>
    [QueueTask(Name = "MessageTask.SendEmail", Semaphore = 1)]
    public Task SendEmail(SendEmailDto email) => messageService.SendEmailAsync(email);

}
