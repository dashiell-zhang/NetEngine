using Observability.Models;
using OpenTelemetry;
using System.Diagnostics;

namespace Observability.Processors;

/// <summary>
/// 在进入 OTLP 批次前限制可导出的标签，移除动态 URL、查询内容及异常详情
/// </summary>
internal sealed class TraceContentProcessor(DatabaseTracingOptions database) : BaseProcessor<Activity>
{

    /// <summary>
    /// 默认忽略没有上游操作的连接和轮询，避免后台维护形成大量独立链路
    /// </summary>
    public override void OnStart(Activity activity)
    {

        if (!database.IncludeRootSpans && activity.Source.Name == "Npgsql" && activity.ParentSpanId == default)
        {
            activity.IsAllDataRequested = false;
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }

    }


    /// <summary>
    /// 仅保留框架的固定字段和协议摘要，不把原始请求或驱动状态消息传给外部系统
    /// </summary>
    public override void OnEnd(Activity activity)
    {

        if (!activity.Recorded)
            return;

        if (!string.IsNullOrEmpty(activity.StatusDescription))
            activity.SetStatus(activity.Status);

        if (activity.Source.Name == "Npgsql" && !database.IncludeSqlText)
            activity.DisplayName = activity.GetTagItem("db.operation.name") as string ?? "PostgreSQL";

        foreach (var tag in activity.TagObjects.ToArray())
        {
            if (!Allowed(tag.Key))
                activity.SetTag(tag.Key, null);
        }

        // 关联节点只需保留上下文，链接属性可能包含原始业务数据
        foreach (ref var link in activity.EnumerateLinks())
        {
            if (link.Tags is not null)
                link = new ActivityLink(link.Context);
        }

        // 驱动异常可能附带 SQL 和实参，只保留原事件时间和异常类型
        foreach (ref var item in activity.EnumerateEvents())
        {
            var type = item.Tags.FirstOrDefault(tag => tag.Key == "exception.type").Value as string;
            if (type is not null)
            {
                activity.SetTag("error.type", type);
                item = new ActivityEvent("exception", item.Timestamp, new ActivityTagsCollection { { "exception.type", type } });
            }
            else
            {
                item = new ActivityEvent("event", item.Timestamp);
            }
        }

    }


    /// <summary>
    /// 限制可导出的标准字段与框架发布的任务和事件元数据
    /// </summary>
    private bool Allowed(string key)
    {

        return key is "http.route" or "http.request.method" or "http.response.status_code" or "url.scheme"
            or "network.protocol.version" or "network.protocol.name" or "server.port" or "error.type" or "exception.type"
            or "db.system" or "db.system.name" or "db.namespace" or "db.name" or "db.operation" or "db.operation.name"
            or "messaging.system" or "messaging.destination.name" or "messaging.operation.name" or "messaging.operation.type"
            or "messaging.message.id" or "netengine.cancelled" or "netengine.event.handler"
            or "netengine.task.attempt" or "netengine.task.name" or "netengine.task.type" or "netengine.task.result"
            || (database.IncludeSqlText && key is "db.query.text" or "db.statement");

    }

}
