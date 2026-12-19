# OpenTelemetry 可观测性

**解决什么问题**　接口变慢或后台任务失败时，单看总耗时很难判断问题出在哪一步。OpenTelemetry 把请求、业务方法和下游调用串成链路，让你对照运行指标和相关日志定位原因。

**场景示例**　管理员反馈保存站点设置很慢。打开这次请求的 `Site.Update` 节点，先看各次 PostgreSQL 操作花了多久。如果数据库操作都很快，再检查这次调用是否花了较长时间等待并发许可。

`Client.WebAPI`、`Admin.WebAPI` 和 `TaskService` 已接入 OpenTelemetry。**采集默认关闭，启用后的默认目标是 [NetEngine 轻量接收端](ObservabilityServer.md)**。`Admin.App` 通过管理端 API 查询，不连接 OTLP 端口，也不需要写入密钥。

| 想了解什么 | 从哪里看 |
|---|---|
| 一次请求慢在哪一步 | [链路](#链路)记录请求、业务方法、数据库和下游调用的耗时及父子关系 |
| 最近一段时间是否出现异常 | [指标](#指标)汇总请求耗时、运行时资源、任务执行结果和日志缓冲情况 |
| 某一步执行时写了哪些日志 | [日志](#日志)可按整条链路的 `TraceId` 筛选，再用 `SpanId` 定位单个节点 |

## 从本机开始

日常排查可以直接在管理后台从性能曲线进入对应时段的链路，再查看节点和关联日志。自研方案只需增加一个 .NET 接收进程和一个独立的 PostgreSQL 观测库，不必另外部署 Collector、ClickHouse 或管理面板。

1. [准备观测库并启动接收端](ObservabilityServer.md#准备观测库)，使用 `Project` 启动配置，确认 `https://localhost:4318/healthz` 返回 `200`。在 [Admin.WebAPI 配置观测读连接并授权](ObservabilityServer.md#管理端接入)。
2. 在业务宿主自己的终端中启用采集，输入与接收端 `ObservabilityServer:ApiKey` 相同的密钥。以下为 PowerShell 7.1+ 示例；首次只验证 HTTP 请求时，可先关闭队列和广播的上下文传播，无需为此次验证增加业务追踪附表。

```powershell
${env:OpenTelemetry__Otlp__Headers__X-Api-Key} = Read-Host 'NetEngine OTLP API Key' -MaskInput
$env:OpenTelemetry__Enabled = 'true'
$env:OpenTelemetry__Tracing__QueueTask__PropagateContext = 'false'
$env:OpenTelemetry__Tracing__EventBus__PropagateContext = 'false'
dotnet run --project Presentation/Client.WebAPI/Client.WebAPI.csproj --launch-profile Project
```

3. 访问一个普通业务接口，按响应头中的 `TraceId` [查询链路](ObservabilityServer.md#管理端链路追踪)。若接口写了符合过滤条件的日志，可从节点打开关联日志。开发环境每 10 秒导出一次指标，性能页默认截止到当前分钟的起点；跨过整分钟后刷新查看。`/healthz` 和 `/swagger` 默认不产生请求链路。

三个宿主已分别填入服务名，使用 `HttpProtobuf`。`Development` 环境上报到 `https://localhost:4318`，基础配置为 `http://127.0.0.1:4318`。两者均默认关闭采集；使用文件启用时请修改实际生效的环境配置。Linux 服务请按 [systemd 采集密钥](Deployment.md#systemd-采集密钥)配置带连字符的请求头。容器内的 `localhost` 和 `127.0.0.1` 均指向容器自身，跨容器时需改用可达地址。

### 用一个 TraceId 查看跨进程调用

WebAPI 对已采样的入站请求返回 `TraceId` 响应头。前端可通过 `response.headers.get('TraceId')` 取得 32 位十六进制标识，用它查询链路和日志。未开启请求追踪、命中排除路径或未被采样时，该头不存在。标识不代表数据已写入后端，批量导出需要时间。

为参与调用的宿主设置不同的服务名，使用同一个观测后端。涉及[事件广播](EventBus.md#广播追踪)或[队列任务](TaskService.md#任务追踪与指标)时，在生产端和消费端开启相应的追踪与上下文传播。

调用业务接口后，在管理端「链路追踪」中粘贴响应头中的 `TraceId` 查看跨服务瀑布图，在「日志查询」中使用同一个标识查看关联日志。HTTP 服务端节点的耗时是接口处理时间，整条链路还可能包括异步等待和消费时间。

### 查看输入输出和异常

在 NetEngine 管理端的瀑布图中选中节点，打开右侧「概览」。`Development` 环境下，入站 HTTP、业务和广播节点可显式标记 `netengine.input.*`、`netengine.output.*` 的 `bool` 或 `int` 摘要。页面按输入和输出分组，显示去掉前缀后的字段名。

`netengine.outcome` 的 `no_error_recorded` 表示当前节点未记录错误，`error` 表示记录了错误，`cancelled` 表示显式标记了取消。Span 状态为 `UNSET` 并不表示失败。查看失败节点的 `error.type` 和「事件」页签可定位异常类型，父子节点可能标记同一个异常。

业务代理、后台任务和 Web 统一异常处理中的 `TimeoutException` 以及直接包装它的取消异常均按故障记录。其他取消异常按取消记录，任务指标的结果标签使用 `canceled`，开发环境的通用节点摘要使用 `cancelled`。

摘要只记录代码主动选择的字段，不自动序列化方法参数、返回对象、SQL 参数、Redis 内容或异常堆栈。不要将敏感信息或动态业务标识放入标签名或值。非开发环境不导出上述输入、输出和 `netengine.outcome` 摘要，已有的错误状态与类型仍可用。

### 只开启需要的信号

总开关打开后，链路、指标和日志默认全部启用。按需修改 `OpenTelemetry` 下的三个开关。

| 目标 | `Tracing:Enabled` | `Metrics:Enabled` | `Logs:Enabled` |
|---|---|---|---|
| 仅采集指标 | `false` | `true` | `false` |
| 追踪请求并关联日志 | `true` | `false` | `true` |
| 仅导出日志 | `false` | `false` | `true` |

### 接通队列与广播

模板中两项 `PropagateContext` 默认为 `true`。上面的入门配置显式关闭了它们，入队与执行、发布与监听仍可分别追踪。要跨进程接续同一条链路，先按下表准备存储，再在生产端和消费端启用对应的追踪与传播，重启后触发新任务或事件。

| 场景 | `OpenTelemetry:Tracing` 下的传播开关 | 存储准备 |
|---|---|---|
| [队列任务](TaskService.md#任务追踪与指标) | `QueueTask:PropagateContext` | 在所属模块业务库准备 `QueueTaskTrace` |
| [数据库广播](EventBus.md#广播追踪) | `EventBus:PropagateContext` | 在事件写库准备 `EventBusTrace` |
| [Redis 广播](EventBus.md#广播追踪) | `EventBus:PropagateContext` | 沿用原 Stream，无需新表或新键 |

宿主不会自动建表。已有数据库请先核对[追踪附表与迁移归属](RepositoryTool.md#追踪附表)。关闭传播后，宿主不访问对应附表，也不向 Redis 消息写入追踪字段。普通 HTTP 调用、定时任务本身、指标和日志均无需附表。

## 数据去向

```text
Client.WebAPI / Admin.WebAPI / TaskService
  ├─ ActivitySource、Meter、ILogger → OpenTelemetry → OTLP 接收端 → 观测存储
  └─ ILogger → DatabaseLogger → 缓冲与落盘 → PostgreSQL 日志库
```

每个宿主的三类信号共用一个 OTLP 目的地。按实际运行需求选择：

| 场景 | 建议 |
|---|---|
| 希望复用现有 PostgreSQL 和管理端权限，主要看请求、依赖、运行时与任务指标 | 使用默认的 [NetEngine 接收端](ObservabilityServer.md)。单实例无需额外 Redis，按天自动维护分区和保留期 |
| 线上写入持续积压、长时间范围查询影响数据库，或需要自定义仪表盘和告警 | 先核对采样、保留期和资源瓶颈，按实际峰值测试 [SigNoz](SigNoz.md#接入宿主) 的 Collector 和 ClickHouse，再决定是否切换 |

两张追踪附表只保存异步调用的上游标识和状态。日志库无需增加表，数据库日志与观测平台分别管理权限和保留期。

## 配置参考

下表中的键相对于 `OpenTelemetry` 节。配置在启动时读取。未配置该节、总开关为 `false` 或全部信号关闭时，宿主不注册 OpenTelemetry 采集和导出管道，原有数据库日志与其他 AOP 行为照常工作。单独关闭某个信号时，框架跳过该信号其余参数的绑定和校验。

| 配置 | 模板默认值 | 用途 |
|---|---|---|
| `Enabled` | `false` | 总开关。开发环境也显式关闭 |
| `ServiceName` | `Client.WebAPI`、`Admin.WebAPI` 或 `TaskService` | 内置宿主各有预设，新宿主须指定。不同服务分别命名，同一服务的副本使用相同名称 |
| `ServiceNamespace` | 空字符串 | 可选。同一系统的服务可以共用命名空间，留空时框架不设置 `service.namespace` |
| `ServiceVersion` | 空字符串 | 回退到入口程序集版本。部署时可指定发布版本 |
| `Otlp:Endpoint` | `http://127.0.0.1:4318` | 三个业务宿主在 `Development` 环境覆盖为 `https://localhost:4318`。填写 HTTP 或 HTTPS 基础地址，不含账号、查询串、片段或信号后缀。显式留空会导致启用采集的宿主启动失败 |
| `Otlp:Protocol` | `HttpProtobuf` | 框架追加 `/v1/traces`、`/v1/metrics`、`/v1/logs`。目标支持 OTLP/gRPC 时可改用 `Grpc` 和对应端口 |
| `Otlp:Headers` | `{}` | 自研接收端要求 `X-Api-Key`，通过安全配置注入原值，无需 URL 编码。键只含英文字母、数字、`-` 或 `_`。值不能为空或含换行、逗号 |
| `Otlp:TimeoutMilliseconds` | `10000` | 单次 OTLP 请求超时，单位毫秒 |
| `Tracing:Enabled`、`Metrics:Enabled`、`Logs:Enabled` | 均为 `true` | 分别在总开关开启后生效。仅启用指标或日志时不建立业务追踪或访问附表 |

三类信号共用 `service.name`、可选的 `service.namespace`、`service.version`、`deployment.environment.name`、`host.name` 和 `service.instance.id`。环境名来自宿主环境，机器名在启动时自动读取 `Environment.MachineName`，无需单独配置。容器内通常上报容器主机名，不一定是物理服务器名称。实例标识在每次启动时重新生成，可区分同一机器上的多个进程。

服务名和宿主环境名去除首尾空白后分别不能超过 256 个 UTF-16 代码单元，超限时宿主启动失败。超时及周期必须为正数。宿主能启动不代表接收端可达或写入凭据有效。

### 链路

以下键相对于 `OpenTelemetry:Tracing`。

| 配置 | 模板默认值 | 行为 |
|---|---|---|
| `Sampling:Type` | `ParentBasedTraceIdRatio` | 遵循父级决定，根节点按比例采样。可选 `TraceIdRatio` 根据 TraceId 独立决定，不保证遵循上游标志 |
| `Sampling:Ratio` | `1.0` | 取值 0 到 1。默认策略下设为 0 仍可能接收上游已采样的请求 |
| `AspNetCore:Enabled` | `true`，仅 Web | 按路由模板采集服务端请求。[统一异常处理](WebAPI.md#swagger-与异常处理)返回的内部故障记为错误，普通校验失败不按内部故障记录 |
| `AspNetCore:ExcludedPaths` | `/healthz`、`/swagger`、`/_framework`、`/_content` | Web 模板按路径段前缀排除请求链路。`/healthzExtra` 不匹配 `/healthz`。HTTP 指标仍包含健康检查 |
| `HttpClient:Enabled` | `true` | 跟踪 HttpClient 外呼，沿用 .NET 的 W3C 请求传播 |
| `PostgreSql:Enabled` | `true` | 采集 Npgsql 操作。不要对同一次数据库调用重复添加 EF 追踪 |
| `PostgreSql:IncludeRootSpans` | `false` | 跳过没有父节点的独立数据库操作。排查后台扫描、维护或日志写库时可短期开启，留意采集量 |
| `PostgreSql:IncludeSqlText` | `false` | 默认移除 SQL 文本和参数。显式开启可能暴露 SQL 原文和字面量，只在已脱敏的隔离环境使用 |
| `BusinessMethod:Enabled` | `true` | 追踪标注 `[Trace]` 的业务方法 |
| `QueueTask:Enabled`、`EventBus:Enabled` | 均为 `true` | 分别跟踪任务和广播的生产、消费 |
| `QueueTask:PropagateContext`、`EventBus:PropagateContext` | 均为 `true` | 仅在对应追踪启用时生效。准备附表前可以单独关闭 |
| `ScheduleTask:Enabled` | `true`，仅 Worker | 每次实际定时调用创建独立根节点 |

### 导出批次

`OpenTelemetry:Tracing:Batch` 和 `OpenTelemetry:Logs:Batch` 分别配置，默认值相同。两个队列互相独立。

| 配置 | 默认值 | 作用 |
|---|---|---|
| `MaxQueueSize` | `2048` | 内存待导出记录上限 |
| `MaxExportBatchSize` | `512` | 单批记录上限，不能大于队列容量 |
| `ScheduledDelayMilliseconds` | `5000` | 未满一批时的调度等待时间 |
| `ExportTimeoutMilliseconds` | `30000` | SDK 批处理器导出超时配置。网络请求还受 `Otlp:TimeoutMilliseconds` 约束 |

### 指标

以下键相对于 `OpenTelemetry:Metrics`。布尔选项分别订阅对应的 .NET Meter。采集不依赖 Span 是否被采样。使用自研接收端时，可在[管理端性能监控](ObservabilityServer.md#管理端性能监控)查看请求、运行时、依赖和任务指标。

| 配置 | 模板默认值 | 关注的指标 |
|---|---|---|
| `ExportIntervalMilliseconds` | `60000`，开发环境 `10000` | 周期导出间隔，单位毫秒 |
| `AspNetCore` | `true`，仅 Web | `http.server.request.duration`、`http.server.active_requests`，按路由模板、响应状态查看请求量与耗时 |
| `HttpClient` | `true` | `http.client.request.duration`、`http.client.request.time_in_queue` 和连接情况，默认排除框架自身的 OTLP 上报 |
| `Runtime` | `true` | `dotnet.process.cpu.time`、`dotnet.process.memory.working_set`、`dotnet.gc.collections`、`dotnet.thread_pool.queue.length`、`dotnet.exceptions` 等 |
| `PostgreSql` | `true` | `db.client.connection.count`、`db.client.operation.duration`、`db.client.operation.failed` 等。排除连接池名称等可能含连接配置的维度 |
| `DatabaseLogger` | `true` | 订阅[数据库日志指标](DatabaseLogger.md#指标与故障报告)。`logger.database.` 下包括 `dropped`、`failures`、`buffered`、`buffered.bytes`、`spool.files`、`spool.bytes`、`rejected.files` |
| `LocalFileLogger` | `false` | 使用文件日志时订阅 `logger.localfile.` 下的 `dropped`、`failures`、`buffered`、`buffered.bytes`。此选项本身不会启用文件日志 |
| `QueueTask`、`ScheduleTask` | 均为 `true`，仅 Worker | `netengine.task.executions`、`netengine.task.duration`（秒）和 `netengine.task.retries`，不增加队列积压轮询 |

默认使用 `Delta` 导出单调计数器和直方图。新出现的路由、状态码等标签组合从首个上报周期开始计数，工作集、线程数等快照仍按当前值读取。若某个周期的增量丢失，后续上报无法补齐。目标平台需要累计值时，在采集宿主设置环境变量 `OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE=cumulative` 并重启。

开启 `HttpClient` 指标后，框架为日志、链路和指标的 OTLP 导出使用独立客户端，适用于 `HttpProtobuf` 和 `Grpc`。按客户端隔离，不按地址或路径过滤。同一端口上的业务请求仍会计入指标。此设置不影响入站 HTTP 指标或历史数据。

通过 `OTEL_EXPORTER_OTLP_CERTIFICATE`、`OTEL_EXPORTER_OTLP_CLIENT_CERTIFICATE` 或 `OTEL_EXPORTER_OTLP_CLIENT_KEY` 配置自定义 CA 或双向 TLS 时，沿用 SDK 的证书处理，导出请求可能计入出站指标。自行替换 `OtlpExporterOptions.HttpClientFactory` 时也需单独确认指标范围。

任务指标按声明名、类型和结果聚合，详见[任务追踪与指标](TaskService.md#任务追踪与指标)。管理端「性能监控 → 后台任务」展示执行、失败、重试次数和平均耗时。使用 SigNoz 时搜索 `netengine.task`，按实际聚合类型选择统计方式。

### 日志

以下键相对于 `OpenTelemetry:Logs`。同一次 `ILogger` 调用可由多个提供程序分别处理。OpenTelemetry 只接收通过过滤的新日志，不从[数据库日志](DatabaseLogger.md#与-opentelemetry-日志并用)或本地积压文件补采。

| 配置 | 模板默认值 | 行为 |
|---|---|---|
| `IncludeFormattedMessage` | `true` | 允许 SDK 生成格式化文本，发送前用过滤后的消息模板替换文本，避免格式化实参进入消息体 |
| `ParseStateValues` | `true` | 允许 SDK 解析日志状态。处理器只保留可识别的模板和异常类型，舍弃结构化实参 |
| `IncludeScopes` | `false` | SDK 原始日志作用域默认不导出。作用域可能含有身份和业务字段，开启前必须逐一审查所有作用域内容 |
| `Batch` | 见导出批次 | 有界异步导出，与 Tracing 分开设置 |

日志级别使用标准的 `Logging:OpenTelemetry:LogLevel`。下面给出 Web 宿主的默认过滤。Worker 省略 Web 相关类别，对 `TaskService.Core.QueueTask.QueueTaskBackgroundService` 和 `TaskService.Core.ScheduleTask.ScheduleTaskBackgroundService` 设为 `Error`。其他日志通道仍使用各自的配置。

```json
{
  "Logging": {
    "OpenTelemetry": {
      "LogLevel": {
        "Default": "Information",
        "Microsoft.AspNetCore": "Warning",
        "Microsoft.EntityFrameworkCore": "Warning",
        "ProxyRuntime": "None",
        "WebAPI.Core.Libraries.GlobalError": "None",
        "System.Net.Http.HttpClient": "Warning",
        "Npgsql": "Warning"
      }
    }
  }
}
```

在业务方法内照常调用 `ILogger<T>`。例如，下面的日志在导出时保留模板 `库存检查完成，剩余 {Count} 件`，舍弃 `count` 的实际值。

```csharp
logger.LogInformation("库存检查完成，剩余 {Count} 件", count);
```

当 `Activity.Current` 有效时，SDK 会把当前 `TraceId` 和 `SpanId` 写入日志。查询整条链路用 `TraceId`，定位具体操作再加 `SpanId`。如果链路未采样、日志级别被过滤或两类数据的保留期不同，可能只能查到其中一类。

导出处理器移除结构化参数和异常正文。无法提取模板或模板命中常见敏感格式时，正文替换为 `[redacted]`。请使用固定模板，不要把请求正文、凭据、个人信息、支付信息或模型对话拼进文本、类别名、事件名或资源属性。已拼入文本的内容无法可靠过滤。上述处理仅作用于 OpenTelemetry 的副本。

## 业务方法和异步传播

`TraceId` 标识整条链路，`SpanId` 标识其中一次操作（Span）。以 [SiteService.EditSiteAsync](../Application/Application.Service/Site/SiteService.cs) 为例，方法标注了 `[Trace(Name = "Site.Update")]` 和 `[ConcurrencyLimit]`。展开站点编辑请求下的 `Site.Update`，可以看到保存配置时的数据库操作。这个节点的耗时包含等待并发许可的时间。

| 入口 | 在链路中查看 |
|---|---|
| HTTP 请求 | 展开服务端请求，查看[业务节点](SourceGenerator.md#trace)、PostgreSQL 操作和下游 HTTP 调用。默认移除动态 URL、SQL 文本、参数和异常详情 |
| 队列任务 | 从 `QueueTask.Enqueue` 查看各次 `QueueTask.Execute`。同一任务的每次重试都有独立的 `SpanId` |
| 定时任务 | `ScheduleTask.Execute` 是一次调度的根节点。内部的入队和广播可接续该节点 |
| 事件广播 | 从 `EventBus.Publish` 查看各实例、各监听器的 `EventBus.Process`，用 `netengine.event.handler` 和 `service.instance.id` 区分 |

队列和广播按 W3C 格式传递 `traceparent` 与可选的 `tracestate`，不改变业务参数，也不传递 Baggage。上游标识缺失或无效时，消费者仍处理有效消息，独立开始链路。

## 新宿主接入

内置宿主已完成注册。新增宿主时，根据类型选择一个入口。服务注册和开关传递的完整顺序见 [Client.WebAPI](../Presentation/Client.WebAPI/Program.cs)、[Admin.WebAPI](../Presentation/Admin.WebAPI/Program.cs) 和 [TaskService](../Presentation/TaskService/Program.cs)。

| 宿主 | 启动入口 | 命名空间 |
|---|---|---|
| WebAPI | `var telemetry = builder.AddWebObservability();` | `WebAPI.Core.Extensions` |
| 任务宿主 | `var telemetry = services.AddNetEngineOpenTelemetry(hostContext.Configuration, hostContext.HostingEnvironment);` | `Observability` |

两个入口都返回 [OpenTelemetryOptions](../Infrastructure/Observability/Models/OpenTelemetryOptions.cs)，显式引用此类型时引入 `Observability.Models`。按需将生效的开关传给各组件。以下 WebAPI 片段假设已注册业务上下文，省略其他业务依赖。

```csharp
using EventBus;
using NetEngine.Generated;
using QueueTask.Database;
using Repository;
using WebAPI.Core.Extensions;

var telemetry = builder.AddWebObservability();
builder.Services.AddQueueTaskDatabase<DatabaseContext>(
    tracing: telemetry.TraceQueue,
    propagateContext: telemetry.Tracing.QueueTask.PropagateContext);
builder.Services.BatchRegisterServices(traceBusinessMethods: telemetry.TraceMethods);

if (telemetry.TraceEvents)
    builder.Services.AddEventBusTracing(telemetry.Tracing.EventBus.PropagateContext);
```

每个模块首次注册队列时确定传播策略。在任务宿主中，先注册模块队列，再调用 [AddTaskWorker](TaskService.md#任务追踪与指标)。待监听服务都已注册后，选择[一个广播后端](EventBus.md#新宿主接入)。保留原有的 `AddDatabaseLogger` 注册。

## 生产配置、排障和更换平台

开发联调可暂用 100% 根采样。以下示例通过 HTTPS 向独立部署的接收端导出，根采样率为 5%，暂时关闭队列和广播传播。替换服务名和接收地址，另行注入 `X-Api-Key`。上线前按实际流量压测，根据查询延迟和保留成本调整采样。

```json
{
  "OpenTelemetry": {
    "Enabled": true,
    "ServiceName": "Admin.WebAPI",
    "Otlp": {
      "Endpoint": "https://otlp.example.com",
      "Protocol": "HttpProtobuf",
      "TimeoutMilliseconds": 3000
    },
    "Tracing": {
      "Sampling": { "Type": "ParentBasedTraceIdRatio", "Ratio": 0.05 },
      "QueueTask": { "PropagateContext": false },
      "EventBus": { "PropagateContext": false }
    },
    "Metrics": { "ExportIntervalMilliseconds": 60000 }
  }
}
```

降低采样率减少导出量，也会丢失部分错误链路。任务与广播仍要传播未采样标志，采样率为零不能替代关闭追踪。如果需要按错误或延迟保留数据，应评估 Collector 的尾部采样策略。Collector 只能处理宿主实际发送的链路，无法找回已在宿主端丢弃的节点。

| 现象 | 排查步骤 |
|---|---|
| 打开总开关后启动失败 | 确认实际生效的环境配置已填写 `ServiceName` 和 `Otlp:Endpoint`，按启动错误提示检查协议、采样和批次参数 |
| 三类信号都没有 | 核对环境配置、总开关、服务名、协议、端口、TLS、鉴权和面板时间范围。接收地址要填 OTLP 端口 |
| 有日志和指标，没有链路 | 检查 `Tracing`、父采样决定、排除路径、服务是否通过 DI 获取。使用普通业务路由验证 |
| 有入队，找不到执行 | 核对 Worker 使用的业务库、任务启用状态和计划时间。若任务已执行但链路断开，检查两端的传播开关和 `QueueTaskTrace` |
| 有发布，找不到监听 | 核对两端的后端、Scope 和传播开关，确认发布时监听实例已经启动。数据库后端还需检查 `EventBusTrace` |
| 指标或日志超量 | 先缩小类别、采集源和实例维度。保留固定的任务名和路由模板，检查后台数据库根节点是否开启 |
| 接收端返回 `401` 或 `415` | 检查采集宿主的 `X-Api-Key` 是否与接收端一致，确认使用 `HttpProtobuf` 和 OTLP 基础地址 |
| 接收端离线或积压 | 业务宿主的 `/healthz` 不检查 OTLP 导出。单独检查[接收端健康状态](ObservabilityServer.md#启动接收端)和写入延迟。导出队列有上限，满载、超时和停机时可能丢失数据，恢复后用新请求验证 |
| 希望立即停用 | 关闭总开关并重启对应宿主。无需删除表，仍需按历史数据保留要求维护附表 |

切换到 SigNoz 时，按[切换步骤](SigNoz.md#接入宿主)更换每个采集宿主的目标地址、协议和鉴权头，保留服务名和业务埋点。切换只影响后续上报，不会搬迁历史数据，也不会把管理端查询改为读取 ClickHouse。
