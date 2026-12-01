using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Net.Http.Headers;
using System.Security.Cryptography;

namespace WebAPI.Core.Filters;

/// <summary>
/// ETag计算过滤器
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class ETagFilter : Attribute, IAsyncResultFilter
{

    /// <summary>
    /// 根据 MVC 格式化后的响应内容生成弱 ETag 并处理 GET 条件请求
    /// </summary>
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {

        var request = context.HttpContext.Request;
        var response = context.HttpContext.Response;
        if (!HttpMethods.IsGet(request.Method) || response.HasStarted || context.Result is not ObjectResult { Value: not null })
        {
            await next();
            return;
        }

        var cancellationToken = context.HttpContext.RequestAborted;
        var originalBody = response.Body;
        using var buffer = new MemoryStream();
        ResultExecutedContext executed;
        try
        {
            response.Body = buffer;
            executed = await next();
            if (executed.Exception != null && !executed.ExceptionHandled)
            {
                return;
            }
            await response.BodyWriter.FlushAsync(cancellationToken);
        }
        finally
        {
            response.Body = originalBody;
        }

        if (!executed.Canceled && executed.Result is ObjectResult { Value: not null } && response.StatusCode == StatusCodes.Status200OK)
        {
            var hash = SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
            var etag = new EntityTagHeaderValue($"\"{Convert.ToBase64String(hash)}\"", isWeak: true);
            response.GetTypedHeaders().ETag = etag;
            if (request.GetTypedHeaders().IfNoneMatch.Any(candidate => candidate.Equals(EntityTagHeaderValue.Any) || candidate.Compare(etag, useStrongComparison: false)))
            {
                // 304 不写响应体，在切换状态前按当前 200 响应的压缩策略补齐 Vary
                var httpContext = context.HttpContext;
                if (httpContext.Features.Get<IHttpsCompressionFeature>() != null &&
                    httpContext.RequestServices.GetService<IResponseCompressionProvider>()?.ShouldCompressResponse(httpContext) == true)
                {
                    var vary = response.Headers.GetCommaSeparatedValues(HeaderNames.Vary);
                    if (!vary.Contains("*") && !vary.Contains(HeaderNames.AcceptEncoding, StringComparer.OrdinalIgnoreCase))
                    {
                        response.Headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.AcceptEncoding);
                    }
                }

                response.StatusCode = StatusCodes.Status304NotModified;
                response.ContentLength = null;
                return;
            }
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(originalBody, cancellationToken);

    }

}
