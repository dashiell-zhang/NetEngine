using Common;
using DistributedLock;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using System.Text.Json;
using WebAPI.Core.Extensions;

namespace WebAPI.Core.Filters;

/// <summary>
/// 缓存过滤器
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class CacheDataFilter : Attribute, IAsyncActionFilter
{

    /// <summary>
    /// 缓存时效有效期，单位 秒
    /// </summary>
    public int TTL { get; set; }


    /// <summary>
    /// 是否使用 Token
    /// </summary>
    public bool IsUseToken { get; set; }


    /// <summary>
    /// 读取或写入请求缓存并在需要时使用分布式锁防止缓存击穿
    /// </summary>
    /// <param name="context">当前操作筛选器上下文</param>
    /// <param name="next">后续操作委托</param>
    /// <returns>筛选器执行任务</returns>
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {

        var distributedCache = context.HttpContext.RequestServices.GetRequiredService<IDistributedCache>();
        var cancellationToken = context.HttpContext.RequestAborted;

        string? cacheKey = null;
        IDistributedLockHandle? lockHandle = null;

        try
        {
            try
            {
                var request = context.HttpContext.Request;
                var keyData = new
                {
                    Action = context.ActionDescriptor.DisplayName,
                    request.Method,
                    PathBase = request.PathBase.Value,
                    Path = request.Path.Value,
                    RouteValues = context.RouteData.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value),
                    Parameters = context.HttpContext.GetParameters(),
                    Authorization = IsUseToken ? request.Headers.Authorization.ToString() : null
                };

                cacheKey = "CacheData_" + CryptoHelper.MD5HashData(JsonHelper.ObjectToJson(keyData));
                var cacheInfo = await ReadCachedResponseAsync(distributedCache, cacheKey, cancellationToken);

                if (cacheInfo == null)
                {
                    var distributedLock = context.HttpContext.RequestServices.GetRequiredService<IDistributedLock>();
                    do
                    {
                        lockHandle = await distributedLock.TryLockAsync(cacheKey, TimeSpan.FromSeconds(60), cancellationToken: cancellationToken);
                        if (lockHandle == null)
                        {
                            await Task.Delay(200, cancellationToken);
                        }

                        cacheInfo = await ReadCachedResponseAsync(distributedCache, cacheKey, cancellationToken);
                    } while (lockHandle == null && cacheInfo == null);
                }

                if (cacheInfo != null)
                {
                    context.Result = cacheInfo.ToObjectResult();
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<CacheDataFilter>>();
                logger.LogError(ex, "缓存模块异常-In");
            }

            var actionExecutedContext = await next();

            try
            {
                if (cacheKey is not null && actionExecutedContext.Exception is null
                    && actionExecutedContext.Result is ObjectResult objectResult && objectResult.Value != null)
                {
                    var jsonOptions = context.HttpContext.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
                    var cachedResponse = new CachedResponse
                    {
                        StatusCode = objectResult.StatusCode ?? (objectResult.Value as ProblemDetails)?.Status ?? context.HttpContext.Response.StatusCode,
                        IsStringResult = objectResult.Value is string,
                        Value = objectResult.Value is string text
                            ? JsonSerializer.SerializeToElement(text)
                            : JsonSerializer.SerializeToElement(objectResult.Value, jsonOptions)
                    };
                    await distributedCache.SetStringAsync(cacheKey, JsonHelper.ObjectToJson(cachedResponse),
                        new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(TTL) }, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<CacheDataFilter>>();
                logger.LogError(ex, "缓存模块异常-Out");
            }
        }
        finally
        {
            if (lockHandle is not null)
            {
                try
                {
                    await lockHandle.DisposeAsync();
                }
                catch (Exception ex)
                {
                    var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<CacheDataFilter>>();
                    logger.LogError(ex, "缓存模块释放分布式锁异常");
                }
            }
        }

    }


    /// <summary>
    /// 读取缓存响应，读取和反序列化异常交由过滤器记录并回源
    /// </summary>
    private static async Task<CachedResponse?> ReadCachedResponseAsync(IDistributedCache cache, string key, CancellationToken cancellationToken)
    {

        var json = await cache.GetStringAsync(key, cancellationToken);
        return json is null ? null : JsonHelper.JsonToObject<CachedResponse>(json);

    }


    /// <summary>
    /// 保存对象响应的返回值和 HTTP 状态码
    /// </summary>
    private sealed class CachedResponse
    {

        /// <summary>
        /// 原始对象响应的 HTTP 状态码
        /// </summary>
        public int StatusCode { get; set; }


        /// <summary>
        /// 原始返回值是否为字符串，用于恢复 MVC 的字符串格式协商
        /// </summary>
        public bool IsStringResult { get; set; }


        /// <summary>
        /// 保存原始字符串或按 MVC 配置序列化的 JSON 值
        /// </summary>
        public JsonElement Value { get; set; }


        /// <summary>
        /// 恢复缓存响应并保留字符串结果的原有处理方式
        /// </summary>
        public ObjectResult ToObjectResult()
        {

            object? value = IsStringResult ? Value.GetString() : Value;
            return new ObjectResult(value) { StatusCode = StatusCode };

        }

    }

}
