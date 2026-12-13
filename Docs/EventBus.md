# EventBus：跨进程广播通知

**解决什么问题**　配置或缓存发生变化时，每个正在运行的实例都需要知道这件事。EventBus 用 Redis 或数据库广播事件，同一范围内注册了对应监听器的实例都会参与处理，包括发布方自身。

**场景示例**　管理员修改了定时任务的执行时间。`Admin.WebAPI` 保存配置后发布 `TaskSetting.Changed`，各个非 Debug 模式的任务宿主收到通知，随即[重新读取自己的任务配置](TaskService.md#非-debug-模式)，无需逐台重启。

只需一个 Worker 领取的工作使用 [QueueTask](TaskService.md#队列任务)。当前请求需要处理结果时直接调用应用服务。事件发布与业务写入分别提交，进程重启后会跳过启动前的事件。

## 快速接入

以下以商品修改后清理各实例缓存为例，示例类型需自行添加

### 1. 确认配置

`Admin.WebAPI`、`Client.WebAPI`、`TaskService` 已注册 EventBus，`Application.Service` 已引用公共事件组件，无需重复注册。在参与广播的宿主配置中使用：

```json
{
  "EventBus": {
    "Provider": "Redis",
    "Scope": "NetEngine:Production",
    "Retention": "01:00:00"
  }
}
```

互通实例必须使用相同的 `Provider`、`Scope` 和存储目标。Redis 后端要求 Redis 6.2+，使用 `ConnectionStrings:eventBusRedisConnection`，未配置时宿主选择 `redisConnection`；需要互通的服务必须连接同一 Redis 数据库，不能随业务锁的库编号分别隔离。开发配置使用 `NetEngine:Development`，不同环境应使用不同 Scope

Redis 连接串必须包含至少一个服务器地址。缺少地址或使用无法识别的选项名时，宿主会在注册 EventBus 时直接报错。

### 2. 声明监听

约定事件名为 `Product.Changed`，参数为 `long` 类型的商品 ID。在 `Application.Service` 中添加监听服务，内置宿主通过 `BatchRegisterServices` 完成注册。

```csharp
using EventBus;
using Microsoft.Extensions.DependencyInjection;
using SourceGenerator.Runtime.Attributes;
using System.Collections.Concurrent;

namespace Application.Service;

/// <summary>
/// 保存当前进程的商品名称缓存并监听变更
/// </summary>
[RegisterService(Lifetime = ServiceLifetime.Singleton)]
public class ProductCacheService
{

    /// <summary>
    /// 当前进程缓存的商品名称，以商品 ID 为键
    /// </summary>
    public ConcurrentDictionary<long, string> ProductNames { get; } = new();


    /// <summary>
    /// 清理商品缓存，让后续查询重新加载数据
    /// </summary>
    [EventSubscribe("Product.Changed")]
    public Task OnProductChangedAsync(long productId)
    {

        ProductNames.TryRemove(productId, out _);
        return Task.CompletedTask;

    }

}
```

业务读写缓存时注入同一个 `ProductCacheService`，通过 `ProductNames` 访问字典。服务注册为 Singleton，每个进程各持有一份字典；收到广播后删除对应商品，后续读取时重新加载

### 3. 发布事件

不要求业务保存与事件发布保持事务一致性时，直接使用 EventBus 即可，无需搭配 QueueTask。在业务应用服务中注入 `IEventPublisher eventPublisher`，保存成功后发布：

```csharp
using EventBus;

// 完成原有业务校验和实体修改后保存
await db.SaveChangesAsync(cancellationToken);
await eventPublisher.PublishAsync("Product.Changed", productId, cancellationToken);
```

`db` 为业务写入上下文，`productId` 为已修改商品的 ID。有外层显式事务时，在 `CommitAsync` 成功后发布

`PublishAsync` 成功仅表示事件已保存到后端，不代表监听已完成。发布不加入业务事务，失败时业务数据可能已经提交；异常或取消也不代表事件一定未写入

### 4. 配合 QueueTask 事务入队

需要业务数据与广播任务一起提交时，注入 `QueueTaskProducer<DatabaseContext>`，用事务入队替代直接发布：

```csharp
using Microsoft.EntityFrameworkCore;

await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

// 修改商品数据，同时加入待发送的广播任务
queueTaskService.Create("Product.PublishChanged", productId);

await db.SaveChangesAsync(cancellationToken);
await transaction.CommitAsync(cancellationToken);
```

入队服务与业务必须共用同一个 Scoped `DatabaseContext`，使用 `Create`，不能使用独立保存的 `CreateSingleAsync`

声明并启用名为 `Product.PublishChanged` 的队列任务，由任务调用应用服务，等待 `eventPublisher.PublishAsync("Product.Changed", productId)` 完成，发布异常继续向外抛出。任务声明与启用方式见 [QueueTask](TaskService.md#队列任务)

事务回滚时，业务数据和任务记录一起回滚；提交后由 TaskService 发布广播。队列最多自动执行 3 次，耗尽后需手动重试；重复发布要求监听幂等。队列成功仅表示发布完成，不等待各实例消费成功

## 事件与监听约定

- **事件名与参数**　按事件名精确匹配，区分大小写。名称不能为空白，最多 1024 个字符。发布方可以直接传 `long`、`Guid`、字符串或可用 JSON 序列化的 DTO。接收参数的监听按声明的类型反序列化，多个方法可以订阅同一个名字
- **监听签名**：公开、非泛型实例方法，可接收零个或一个业务参数，并可在末尾声明宿主停机用的 `CancellationToken`，返回 `Task` 或 `ValueTask`。无需为监听添加 `virtual`；使用代理时遵循 [AutoProxy 规则](SourceGenerator.md#autoproxy-方法代理)
- **无参数通知**　调用 `PublishAsync("TaskSetting.Changed")` 即可发布。省略业务参数或传入 C# 的 `null` 都表示无参数。此时无参监听正常执行，声明了业务参数的监听会记录缺参错误并跳过本次调用。显式传入表示 JSON `null` 的 `JsonElement` 算作有参数，监听按声明的类型反序列化
- **服务注册**：监听服务必须在 `AddRedisEventBus` 或 `AddDatabaseEventBus` 之前加入 DI。同一服务类型有多个实现时，按具体类或不同的具体 Key 注册，参见 [服务注册规则](SourceGenerator.md#服务类型选择规则)
- **依赖与状态**：每次调用创建独立异步作用域。Scoped 监听可以注入 Scoped 依赖。Singleton 监听及其共享状态需要支持并发访问
- **处理逻辑**：保持短小、幂等，传递取消令牌，不启动脱离监听生命周期的后台任务，也不要无条件再次发布相同事件
- **按需重试与限流**：按 [AutoProxy 方法代理](SourceGenerator.md#autoproxy-方法代理) 注册服务后，可在 `public virtual` 监听方法上同时标注 `[EventSubscribe("Product.Changed")]` 和 `[Retry(MaxRetries = 3, DelaySeconds = 2)]`，遇到非取消异常后每隔 2 秒重试，最多重试 3 次。业务需要限制并发时可使用 [ConcurrencyLimit](SourceGenerator.md#concurrencylimit)

## 运行行为

| 情况 | 行为 |
|---|---|
| 正常广播 | 各实例按后端位置读取事件。不同事件、同一事件的多个监听均独立并发执行，EventBus 不设实例级并发上限，监听的开始和完成顺序均无保证 |
| 监听失败 | EventBus 记录该次调用的异常，其他调用可继续执行 |
| 短暂断线 | 同一存活进程从原位置补收，超过历史保留时间的事件可能丢失 |
| 启动或重启 | 跳过启动前的事件；本地状态应从当前数据初始化 |
| 宿主关闭 | 停止读取，通过监听的 `CancellationToken` 通知仍在执行的调用。取消回调和在途监听共用宿主的停机期限，到期后宿主结束等待。已结束的调用不再接收停机通知 |

`Retention` 默认 1 小时，从事件保存到后端时计算。派发前已到期的事件会被跳过；在保留期内派发的监听可以跨过到期时间继续执行。业务需要执行超时时，由监听自行设置，并将宿主停机的取消信号传给下游

没有注册监听的宿主跳过消费游标初始化和轮询，后台仍定期清理过期事件。发布时等待后端确认，连接或写入失败会向调用方抛出异常。WebAPI 可通过已注册的健康检查查看事件后端的连接状态

注册了监听的宿主在启动阶段连接后端并建立消费起点，后端不可用时等待恢复。监听在所有托管服务的 `StartAsync` 完成后开始，本地状态应在此之前完成初始化，且不要在 `StartAsync` 中等待监听结果

## 后端与配置

### 广播追踪

在发布端和监听端按[接通队列与广播](Observability.md#接通队列与广播)启用追踪。下面两个开关位于 `OpenTelemetry:Tracing:EventBus`，修改后重启对应宿主。事件参数和监听方法签名保持不变。

- `Enabled` 控制是否追踪发布和监听。发布节点名为 `EventBus.Publish <事件名>`，每个实际调用的监听器各有一个 `EventBus.Process <事件名>` 节点。使用 `service.instance.id` 和 `netengine.event.handler` 区分实例和方法。
- `PropagateContext` 控制是否把监听节点接到发布节点下。关闭时两端可独立追踪，不访问附表，也不读写 Redis 追踪字段。缺少有效的 `traceparent` 时仍派发有效消息，监听器独立建立链路。仅 `tracestate` 无效时保留有效的父节点。

| 后端 | 启用传播后的存储与清理 |
|---|---|
| Redis | 在原 Stream 消息中增加可选的 `traceparent`、`tracestate`，随消息裁剪。无需新键、新表或额外的 Redis 往返 |
| Database | 将 `EventBusTrace` 和消息放在同一发布事务中写入。读取非空批次时按消息 ID 一次查询附表，单个监听完成后不删除上下文 |

数据库后端先按 `Scope` 删除过期消息，再清理已过期且无对应消息的附表记录。关闭传播期间遗留的记录会在重新开启后按此规则清理。附表缺失或权限不足等可恢复错误可能使链路中断，主消息仍可发布和消费。取消、连接中断或主事务失败仍按原有发布规则处理。

### 切换数据库后端

内置宿主将 `EventBus.Provider` 改为 `Database` 后重启即可切换，互通实例需一起切换。使用前通过 [Repository.Tool 迁移入口](RepositoryTool.md#ef-core-迁移) 准备 `EventBusStream` 和 `EventBusMessage`，启用传播前还需准备 [EventBusTrace](RepositoryTool.md#追踪附表)。宿主不会自动建表。

事件组件拥有独立的 `EventBusDatabaseContext`，业务上下文不接入事件表。宿主传入 `eventBusConnection`，未配置时选择当前业务主库，不使用读副本。三张表继承公共 CD。状态与消息使用雪花主键，追踪附表复用消息主键。Scope 及 Scope+Position 的唯一约束包含软删除行。状态行通过 xmin 并发控制，软删除后仍被内部协议复用。消息读取过滤软删除，过期清理包含软删除消息且不删除状态。游标始终使用 Position，公共发布时间取 CreateTime。

数据库事件连接不加入外层环境事务。数据库后端依赖宿主唯一的 [ID 服务](IdentifierGenerator.md)，其专用 Redis 配置必须准备完整；Redis 后端不注册事件数据库或 ID。数据库后端的广播、重启和监听失败处理规则与 Redis 相同；切换后也不会取消宿主其他能力对 Redis 的依赖

### 配置项

下表列出 [EventBusOptions](../Infrastructure/EventBus/Models/EventBusOptions.cs) 的默认值。内置宿主配置会覆盖 `Scope` 等选项。显式使用 `EventBusOptions`、`EventBusProvider`、`EventEnvelope` 或 `EventRecord` 时引入 `EventBus.Models` 命名空间。

| 选项 | 默认值 | 用途 |
|---|---|---|
| `Provider` | `Redis` | 内置宿主选择 `Redis` 或 `Database` |
| `Scope` | `NetEngine` | 广播范围，非空且不超过 200 个字符 |
| `Retention` | `01:00:00` | 事件历史保留时间及派发有效期，必须大于零 |
| `PollInterval` | `00:00:01` | 未读满一批或读取失败后的等待时间 |
| `CleanupInterval` | `00:01:00` | 过期事件的清理间隔 |
| `BatchSize` | `100` | 每批读取条数，范围 1～1000 |

`PollInterval` 和 `CleanupInterval` 的范围为 1～4294967294 毫秒。同一 Scope 的实例应保持相同 `Retention`，避免共享历史被提前清理

### 新宿主接入

应用服务引用 `Infrastructure/EventBus`，宿主引用所选后端项目。先注册业务服务及监听器，再按需启用广播追踪，最后注册一个后端。后端扩展已包含后台服务。内置宿主已完成这些步骤，无需重复注册。

下面以接入 [OpenTelemetry](Observability.md#新宿主接入) 的新 WebAPI 为例。`telemetry` 来自 `builder.AddWebObservability()`，`eventRedisConnection` 为宿主选定的 Redis 连接。

```csharp
using EventBus;
using EventBus.Redis;
using NetEngine.Generated;

builder.Services.BatchRegisterServices(traceBusinessMethods: telemetry.TraceMethods);

if (telemetry.TraceEvents)
    builder.Services.AddEventBusTracing(telemetry.Tracing.EventBus.PropagateContext);

builder.Services.AddRedisEventBus(eventRedisConnection, options => options.Scope = "NetEngine:Production");
```

不使用 OpenTelemetry 的宿主可调用无参的 `BatchRegisterServices()` 并省略 `AddEventBusTracing`。任务宿主还需在注册后端前调用 [AddTaskWorker](TaskService.md#非-debug-模式)，让广播组件发现配置变更监听器。

使用数据库后端时，先准备模型、表和共享 ID 服务，将上例的 `using EventBus.Redis;` 换成 `using EventBus.Database;`，并将最后一行替换为以下调用。

```csharp
builder.Services.AddDatabaseEventBus(eventWriteConnection, options => options.Scope = "NetEngine:Production");
```

WebAPI 宿主可显式添加 `RedisEventHealthCheck` 或 `DatabaseHealthCheck<EventBusDatabaseContext>`，检查所选事件目标的连接，不发布消息或改变消费位置。TaskService 保持非 HTTP 宿主

手动接入时由扩展方法选择后端；`Provider` 配置用于内置宿主的后端选择。扩展其他后端时，实现 [IEventTransport](../Infrastructure/EventBus/IEventTransport.cs) 并调用 `AddEventBus<TTransport>`
