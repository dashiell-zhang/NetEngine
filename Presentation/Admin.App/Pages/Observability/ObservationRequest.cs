using Admin.App.Services;
using SourceGenerator.Runtime.Attributes;
using System.Net;
using System.Text.Json;

namespace Admin.App.Pages.Observability;

/// <summary>区分临时故障与权限失效，通知同一会话内复用的观测标签</summary>
[RegisterService(Lifetime = ServiceLifetime.Scoped)]
public sealed class ObservationRequest(UserContextService userContext)
{

    internal const string Traces = "traces", Logs = "observability-logs", Metrics = "observability-metrics";
    internal const string PermissionError = "功能权限加载失败，请稍后重试";

    /// <summary>已拒绝访问的观测功能</summary>
    internal event Action<string>? AccessDenied;


    /// <summary>权限请求失败时允许页面重试，空列表仍表示未授权</summary>
    internal async Task<List<string>?> LoadFunctionsAsync()
    {

        try
        {
            return await userContext.GetFunctionList();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            return null;
        }

    }


    /// <summary>仅在身份或授权被拒时使相应功能的本地数据失效</summary>
    internal bool HandleDenied(Exception exception, string function)
    {

        if (exception is not HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized }) return false;
        Deny(function);
        return true;

    }


    /// <summary>同步接口拒绝或链路详情明确撤销的功能权限</summary>
    internal void Deny(string function)
    {

        userContext.RefreshFunctionList();
        AccessDenied?.Invoke(function);

    }


    /// <summary>网络故障、超时、限流和服务端错误允许保留上次查询结果</summary>
    internal static bool IsTransient(Exception exception) => exception is OperationCanceledException or HttpRequestException
    {
        StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError
    };

}