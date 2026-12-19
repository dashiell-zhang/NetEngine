using Microsoft.AspNetCore.Diagnostics;
using Observability;
using Observability.Models;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using System.Diagnostics;

namespace WebAPI.Core.Extensions;

/// <summary>
/// 将 Web 入口的采集策略与任务宿主共用的观测管道组合
/// </summary>
public static class WebObservabilityExtensions
{

    /// <summary>
    /// 按完整路径段排除请求，区分取消、超时等故障与正常业务校验
    /// </summary>
    public static OpenTelemetryOptions AddWebObservability(this WebApplicationBuilder builder)
    {

        var options = builder.Services.AddNetEngineOpenTelemetry(builder.Configuration, builder.Environment);
        if (!options.Enabled)
            return options;

        if (options.Tracing.Enabled && options.Tracing.AspNetCore.Enabled)
        {
            var excluded = options.Tracing.AspNetCore.ExcludedPaths;
            if (excluded.Any(path => string.IsNullOrWhiteSpace(path) || !path.StartsWith('/')))
                throw new InvalidOperationException("OpenTelemetry:Tracing:AspNetCore:ExcludedPaths 的路径必须以 / 起始");

            var segments = excluded.Select(path => new PathString(path)).ToArray();
            builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing.AddAspNetCoreInstrumentation(web =>
            {
                web.Filter = context => !segments.Any(segment => context.Request.Path.StartsWithSegments(segment));
                web.EnrichWithHttpRequest = (activity, request) =>
                {
                    if (!activity.Recorded)
                        return;

                    var response = request.HttpContext.Response;
                    response.OnStarting(() =>
                    {
                        response.Headers["TraceId"] = activity.TraceId.ToHexString();
                        response.Headers.AppendCommaSeparatedValues("Access-Control-Expose-Headers", "TraceId");
                        return Task.CompletedTask;
                    });
                };
                web.EnrichWithHttpResponse = (activity, response) =>
                {
                    var error = response.HttpContext.Features.Get<IExceptionHandlerFeature>()?.Error;
                    if (error is OperationCanceledException { InnerException: not TimeoutException })
                        activity.SetTag("netengine.cancelled", true);
                    else if (error != null && error.GetType().FullName != "Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException")
                    {
                        activity.SetStatus(ActivityStatusCode.Error);
                        activity.SetTag("error.type", error.GetType().FullName);
                    }
                };
            }));
        }

        if (options.Metrics.Enabled && options.Metrics.AspNetCore)
            builder.Services.AddOpenTelemetry().WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation());

        return options;

    }

}
