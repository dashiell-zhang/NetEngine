using WebAPI.Core.Extensions;
using Application.Model.Basic.Log;
using Application.Model.LLM.LlmConversation;
using Application.Model.LLM.LlmApp;
using Application.Model.Shared;
using Application.Model.TaskCenter;
using Application.Interface.Basic;
using Application.Interface.LLM;
using Application.Interface.TaskCenter;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebAPI.Core.Filters;

namespace Admin.WebAPI.Controllers;

/// <summary>
/// 系统运维与配置管理控制器
/// </summary>
[SignVerifyFilter]
[Route("[controller]/[action]")]
[Authorize]
[ApiController]
public class OperationsController(ILogManageService logManageService, ITaskSettingService taskSettingService, IQueueTaskManageService queueTaskManageService, ILlmAppService llmAppService, ILlmConversationManageService llmConversationManageService) : ControllerBase
{

    /// <summary>
    /// 获取日志列表
    /// </summary>
    [HttpGet]
    public Task<PageListDto<LogDto>> GetLogList([FromQuery] LogPageRequestDto request) => logManageService.GetLogListAsync(request, HttpContext.RequestAborted);


    /// <summary>
    /// 获取任务配置列表
    /// </summary>
    [HttpGet]
    public Task<PageListDto<TaskSettingDto>> GetTaskSettingList([FromQuery] PageRequestDto request, [FromQuery] string? category) => taskSettingService.GetTaskSettingListAsync(request, category, HttpContext.RequestAborted);


    /// <summary>
    /// 更新任务配置信息
    /// </summary>
    [HttpPost]
    public Task<bool> UpdateTaskSetting(long taskSettingId, EditTaskSettingDto updateTaskSetting) => taskSettingService.UpdateTaskSettingAsync(User.GetUserId(), taskSettingId, updateTaskSetting);


    /// <summary>
    /// 获取定时任务名称列表（去重）
    /// </summary>
    [HttpGet]
    public Task<List<string>> GetArgsScheduleTaskNameList() => taskSettingService.GetArgsScheduleTaskNameListAsync(HttpContext.RequestAborted);


    /// <summary>
    /// 新增带参定时任务（动态添加支持参数的 ScheduleTask）
    /// </summary>
    [HttpPost]
    public Task<long> CreateScheduleTask(CreateScheduleTaskDto createTaskSetting) => taskSettingService.CreateScheduleTaskAsync(User.GetUserId(), createTaskSetting);


    /// <summary>
    /// 获取队列任务列表
    /// </summary>
    [HttpGet]
    public Task<PageListDto<QueueTaskDto>> GetQueueTaskList([FromQuery] QueueTaskPageRequestDto request) => queueTaskManageService.GetQueueTaskListAsync(request, HttpContext.RequestAborted);


    /// <summary>
    /// 重试队列任务（仅限未成功的任务）
    /// </summary>
    [HttpPost]
    public Task<bool> RetryQueueTask(long id) => queueTaskManageService.RetryQueueTaskAsync(id);


    /// <summary>
    /// 获取 LLM 应用配置列表
    /// </summary>
    [HttpGet]
    public Task<PageListDto<LlmAppDto>> GetLlmAppList([FromQuery] LlmAppPageRequestDto request) => llmAppService.GetLlmAppListAsync(request, HttpContext.RequestAborted);


    /// <summary>
    /// 获取 LLM 调用日志列表
    /// </summary>
    [HttpGet]
    public Task<PageListDto<LlmConversationDto>> GetLlmConversationList([FromQuery] LlmConversationPageRequestDto request) => llmConversationManageService.GetLlmConversationListAsync(request, HttpContext.RequestAborted);


    /// <summary>
    /// 创建 LLM 应用配置
    /// </summary>
    [HttpPost]
    public Task<long> CreateLlmApp(EditLlmAppDto createLlmApp) => llmAppService.CreateLlmAppAsync(User.GetUserId(), createLlmApp);


    /// <summary>
    /// 更新 LLM 应用配置
    /// </summary>
    [HttpPost]
    public Task<bool> UpdateLlmApp(long id, EditLlmAppDto updateLlmApp) => llmAppService.UpdateLlmAppAsync(User.GetUserId(), id, updateLlmApp);


    /// <summary>
    /// 删除 LLM 应用配置
    /// </summary>
    [HttpDelete]
    public Task<bool> DeleteLlmApp(long id) => llmAppService.DeleteLlmAppAsync(User.GetUserId(), id);


    /// <summary>
    /// LLM 调用测试
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<TestLlmAppResultDto>> TestLlmApp(TestLlmAppRequestDto request, CancellationToken cancellationToken)
    {

        try
        {
            return await llmAppService.TestLlmAppAsync(request, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && ex.InnerException is TimeoutException)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout);
        }

    }

}
