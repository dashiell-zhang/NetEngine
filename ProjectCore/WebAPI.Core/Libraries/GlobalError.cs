using Common;
using Microsoft.AspNetCore.Diagnostics;
using WebAPI.Core.Extensions;

namespace WebAPI.Core.Libraries;

public class GlobalError
{

    /// <summary>
    /// 区分请求错误、数据库并发冲突与服务端故障，统一返回错误提示
    /// </summary>
    public static Task ErrorEvent(HttpContext httpContext)
    {

        const int maxParameterPreviewLength = 102400;
        var feature = httpContext.Features.Get<IExceptionHandlerFeature>();
        var error = feature?.Error;
        var logger = httpContext.RequestServices.GetRequiredService<ILogger<GlobalError>>();
        var errorType = error?.GetType();
        if (errorType?.FullName == "Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException" &&
            errorType.Assembly.GetName().Name == "Microsoft.EntityFrameworkCore")
        {
            logger.LogWarning(error, "数据库并发冲突，请求编号 {TraceIdentifier}", httpContext.TraceIdentifier);
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            return httpContext.Response.WriteAsJsonAsync(new { errMsg = "数据已发生变化，请刷新后重试" });
        }

        var ret = new
        {
            errMsg = "系统全局内部异常"
        };

        var parameters = httpContext.GetParameters();
        var parametersJson = JsonHelper.ObjectToJson(parameters);
        bool truncated = parametersJson.Length > maxParameterPreviewLength;
        object loggedParameters = truncated
            ? new { truncated, preview = parametersJson[..maxParameterPreviewLength] }
            : parameters;

        var content = new
        {
            path = truncated ? httpContext.GetBaseUrl() + httpContext.Request.Path : httpContext.GetUrl(),
            parameters = loggedParameters,
            error = new
            {
                error?.Source,
                error?.Message,
                error?.StackTrace,
                InnerSource = error?.InnerException?.Source,
                InnerMessage = error?.InnerException?.Message,
                InnerStackTrace = error?.InnerException?.StackTrace,
            }
        };

        logger.LogError("全局异常：{Content}", JsonHelper.ObjectToJson(content));

        httpContext.Response.StatusCode = error is BadHttpRequestException badRequest
            ? badRequest.StatusCode
            : StatusCodes.Status500InternalServerError;

        return httpContext.Response.WriteAsJsonAsync(ret);

    }

}
