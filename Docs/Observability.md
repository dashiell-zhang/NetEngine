# OpenTelemetry 可观测性

**解决什么问题**　接口变慢或后台任务失败时，单看总耗时很难判断问题出在哪一步。OpenTelemetry 把请求、业务方法和下游调用串成链路，让你对照运行指标和相关日志定位原因。

**场景示例**　管理员反馈保存站点设置很慢。打开这次请求的 `Site.Update` 节点，先看各次 PostgreSQL 操作花了多久。如果数据库操作都很快，再检查这次调用是否花了较长时间等待并发许可。

`Client.WebAPI`、`Admin.WebAPI` 和 `TaskService` 已接入 OpenTelemetry，默认关闭。修改配置后重启对应宿主即可启用基础采集。`Admin.App` 无需注册服务端 SDK。

| 想了解什么 | 从哪里看 |
|---|---|
| 一次请求慢在哪一步 | [链路](#链路)记录请求、业务方法、数据库和下游调用的耗时及父子关系 |
| 最近一段时间是否出现异常 | [指标](#指标)汇总请求耗时、运行时资源、任务执行结果和日志缓冲情况 |
| 某一步执行时写了哪些日志 | [日志](#日志)可按整条链路的 `TraceId` 筛选，再用 `SpanId` 定位单个节点 |

## 从本机开始

先按 [SigNoz Community 本地部署](SigNoz.md#启动) 启动接收端，或准备一个可用的 OTLP 地址。以下示例适用于直接运行在本机的 `Admin.WebAPI`，无需先建追踪附表。

开发环境请将下面的配置合并到目标宿主的 `appsettings.Development.json`。该文件会覆盖 `appsettings.json` 中的总开关，因此仅修改基础配置无法在开发环境开启采集。

模板的 `ServiceName` 和 `Otlp:Endpoint` 默认为空。启用任一信号时必须同时填写。接入其他宿主时分别使用自己的服务名，例如 `Client.WebAPI` 和 `TaskService`。

```json
{
  "OpenTelemetry": {
    "Enabled": true,
    "ServiceName": "Admin.WebAPI",
    "Otlp": {
      "Protocol": "Grpc",
      "Endpoint": "http://127.0.0.1:14317"
    },
    "Tracing": {
      "QueueTask": { "PropagateContext": false },
      "EventBus": { "PropagateContext": false }
    }
  }
}
```

重启后访问一个普通业务接口，或让 TaskService 执行一次任务。在观测平台按服务名和执行时间查找链路。`/healthz` 和 `/swagger` 默认排除，不能用于验证请求追踪。开发环境每 10 秒导出一次指标。使用 SigNoz 时参阅[确认数据](SigNoz.md#确认数据)。

### 只开启需要的信号

总开关打开后，链路、指标和日志默认全部启用。保留上面的服务名和接收地址，按需修改 `OpenTelemetry` 下的三个开关。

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

OTLP 是传输协议。使用仓库中的 Compose 时，Collector 接收数据，ClickHouse 保存链路、指标和日志，SigNoz 提供查询、仪表盘和告警。两张追踪附表只保存异步调用的上游标识和状态。日志库无需增加表，数据库日志与观测平台分别管理权限和保留期。

## 配置参考

下表中的键相对于 `OpenTelemetry` 节。配置在启动时读取。未配置该节、总开关为 `false` 或全部信号关闭时，宿主不注册 OpenTelemetry 采集和导出管道，原有数据库日志与其他 AOP 行为照常工作。单独关闭某个信号时，框架跳过该信号其余参数的绑定和校验。

| 配置 | 模板默认值 | 用途 |
|---|---|---|
| `Enabled` | `false` | 总开关。开发环境也显式关闭 |
| `ServiceName` | 空字符串 | 启用任一信号时必填。为不同服务分别命名，同一服务的多个副本使用相同名称 |
| `ServiceNamespace` | 空字符串 | 可选。同一系统的服务可以共用命名空间，留空时框架不设置 `service.namespace` |
| `ServiceVersion` | 空字符串 | 回退到入口程序集版本。部署时可指定发布版本 |
| `Otlp:Endpoint` | 空字符串 | 启用任一信号时必填，留空会导致宿主启动失败。填写 HTTP 或 HTTPS 基础地址，不包含账号、查询串、片段或信号后缀。本机 Compose 端口见上例 |
| `Otlp:Protocol` | `Grpc` | 也可选择 `HttpProtobuf`，框架追加 `/v1/traces`、`/v1/metrics`、`/v1/logs` |
| `Otlp:Headers` | `{}` | 三种信号共用的键值对象。通过环境变量注入真实值，例如 `OpenTelemetry__Otlp__Headers__Authorization`。键只含英文字母、数字、`-` 或 `_`。值不能为空或含换行、逗号 |
| `Otlp:TimeoutMilliseconds` | `10000` | 单次 OTLP 请求超时，单位毫秒 |
| `Tracing:Enabled`、`Metrics:Enabled`、`Logs:Enabled` | 均为 `true` | 分别在总开关开启后生效。仅启用指标或日志时不建立业务追踪或访问附表 |

三类信号共用 `service.name`、可选的 `service.namespace`、`service.version`、启动时生成的 `service.instance.id` 与取自宿主环境的 `deployment.environment.name`。实例标识用于区分多副本，不能用作稳定的服务名。超时及周期必须为正数。配置无效时修正启动错误中指出的键。接收端暂时离线不会阻止启动。

### 链路

以下键相对于 `OpenTelemetry:Tracing`。

| 配置 | 模板默认值 | 行为 |
|---|---|---|
| `Sampling:Type` | `ParentBasedTraceIdRatio` | 遵循父级决定，根节点按比例采样。可选 `TraceIdRatio` 根据 TraceId 独立决定，不保证遵循上游标志 |
| `Sampling:Ratio` | `1.0` | 取值 0 到 1。默认策略下设为 0 仍可能接收上游已采样的请求 |
| `AspNetCore:Enabled` | `true`，仅 Web | 按路由模板采集服务端请求。内部异常即使映射成 HTTP 400 仍记为错误，普通校验失败不按内部故障记录 |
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

以下键相对于 `OpenTelemetry:Metrics`。布尔选项分别订阅对应的 .NET Meter。采集不依赖 Span 是否被采样。

| 配置 | 模板默认值 | 关注的指标 |
|---|---|---|
| `ExportIntervalMilliseconds` | `60000`，开发环境 `10000` | 周期导出间隔，单位毫秒 |
| `AspNetCore` | `true`，仅 Web | `http.server.request.duration`、`http.server.active_requests`，按路由模板、响应状态查看请求量与耗时 |
| `HttpClient` | `true` | `http.client.request.duration`、`http.client.request.time_in_queue` 和连接情况 |
| `Runtime` | `true` | `dotnet.process.cpu.time`、`dotnet.process.memory.working_set`、`dotnet.gc.collections`、`dotnet.thread_pool.queue.length`、`dotnet.exceptions` 等 |
| `PostgreSql` | `true` | `db.client.connection.count`、`db.client.operation.duration`、`db.client.operation.failed` 等。排除连接池名称等可能含连接配置的维度 |
| `DatabaseLogger` | `true` | 订阅[数据库日志指标](DatabaseLogger.md#指标与故障报告)。`logger.database.` 下包括 `dropped`、`failures`、`buffered`、`buffered.bytes`、`spool.files`、`spool.bytes`、`rejected.files` |
| `LocalFileLogger` | `false` | 使用文件日志时订阅 `logger.localfile.` 下的 `dropped`、`failures`、`buffered`、`buffered.bytes`。此选项本身不会启用文件日志 |
| `QueueTask`、`ScheduleTask` | 均为 `true`，仅 Worker | `netengine.task.executions`、`netengine.task.duration`（秒）和 `netengine.task.retries`，不增加队列积压轮询 |

任务指标按声明名、类型和结果聚合，详见[任务追踪与指标](TaskService.md#任务追踪与指标)。在 SigNoz 中搜索 `netengine.task`。查看执行速率时为累计计数器选择 Rate，至少需要两个连续采样点。直方图在后端可能拆成 `.bucket`、`.sum` 和 `.count`。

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

开发联调可暂用 100% 根采样。以下示例通过 HTTP/Protobuf 导出，根采样率为 5%，暂时关闭队列和广播传播。替换服务名和接收地址后按实际流量压测，再根据保留成本调整采样。

```json
{
  "OpenTelemetry": {
    "Enabled": true,
    "ServiceName": "Admin.WebAPI",
    "Otlp": {
      "Endpoint": "https://collector.example.com:4318",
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
| Collector 离线或积压 | OTLP 不参与 `/healthz`。导出队列有上限，满载、超时和停机时可能丢失观测数据。恢复后用新请求验证，不依赖自动补发。检查独立数据库日志的缓冲与落盘情况 |
| 希望立即停用 | 关闭总开关并重启对应宿主。无需删除表，仍需按历史数据保留要求维护附表 |

更换平台时，将各宿主的 `Otlp` 地址、协议与鉴权头改为新接收端，保留相同的服务名，重启后分别核对三类信号和同一请求的关联。也可以在现有的通用 Collector 层切换导出目的地。后端数据迁移、告警、保留策略及仪表盘由新平台分别配置。
