# TaskService 任务开发

**解决什么问题**　有些工作要按时间重复执行，有些工作要在用户提交请求后交给后台完成。`TaskService` 是独立的 Worker 宿主，分别用定时任务和持久化队列任务处理这两类需求。

**场景示例**　每天凌晨生成一次销售日报，可以用[定时任务](#定时任务)按计划触发。运营人员临时申请补发某一天的日报时，可把日期作为参数写入[队列任务](#队列任务)。接口在入队成功后即可返回，由 Worker 领取任务并在失败时按规则重试。

- 宿主与具体任务：`Presentation/TaskService`
- 调度、队列和任务初始化能力：`ProjectCore/TaskService.Core`
- 任务配置与队列记录：`Infrastructure/QueueTask.Database/Models`，映射到所属模块的业务库
- 管理接口：`Presentation/Admin.WebAPI/Controllers/OperationsController.cs`

TaskService 通过 EventBus 接收跨进程通知。非 Debug 构建内置任务配置变更监听。自行通过 `[EventSubscribe("事件名")]` 注册的监听在 Debug 构建中也可运行，无需在控制台启用。参见 [EventBus 接入说明](EventBus.md)

## 开发前准备

TaskService 至少需要正确配置 PostgreSQL 和 Redis：

```text
Presentation/TaskService/appsettings.json
Presentation/TaskService/appsettings.Development.json
```

- `dbConnection`：读写数据库连接
- `dbReadConnection`：只读连接；为空时回退到 `dbConnection`；宿主构建读取连接时会自动追加 `Options=-c default_transaction_read_only=on`
- `redisConnection`：队列任务跨实例并发锁和其他 Redis 能力

日志、事件和共享 ID 可配置独立连接，默认目标及跨模块共享关系见 [业务模块接入](DatabaseModules.md#redis-与共享资源)。QueueTask、QueueTaskTrace 和 TaskSetting 随所属业务模型迁移

本地依赖、数据库迁移和初始化方式见根目录 [README](../README.md#快速开始)

读写上下文的选择、只读账号要求和多读库配置见 [数据库读写分离](DatabaseReadWriteSeparation.md)

新增任务时，在 `Presentation/TaskService/Tasks` 中创建直接继承 `TaskBase` 的公开非抽象顶层类，将标有 `[ScheduleTask]` 或 `[QueueTask]` 的公开方法声明在该类中。任务特性标错位置会产生编译错误 `TaskDeclaration001`。公开非抽象顶层任务类间接继承 `TaskBase` 会产生编译错误 `TaskDeclaration002`，即使子类没有声明新的任务方法也会报错。

宿主通过 `AddTaskWorker<DatabaseContext>(taskTypes)` 显式选择任务类型并注册为 Scoped 服务，初始化只扫描所选类型，并发控制使用宿主默认 `IDistributedLock`。当前模板选择入口程序集中的公开、非抽象 TaskBase 子类；将任务移到独立类库时，需要调整宿主传入的类型集合，加载类库本身不会扩大消费者范围。一个 Worker 进程只允许选择一个任务库，重复选择会报错：

```csharp
public class ProductTask(IProductService productService) : TaskBase
{
}
```

任务类通过 `Application.Interface` 中的应用接口注入业务服务，同时可以注入所需的任务框架能力。`MessageTask` 通过 `IMessageService` 发送邮件、通过 `ISmsService` 发送短信；实现类由生成器注册到相应接口。业务逻辑与业务编排仍放在 Application 层，任务方法主要负责参数传递和触发应用用例

`MessageTask.SendSMS` 成功表示短信平台已受理请求。自定义 `ISMS` 实现应在平台受理后完成返回的 `Task`，在请求异常或平台拒绝时抛出异常，由队列按现有策略重试

验证码短信的 `VerifyCodeExpiresAt` 与验证码缓存共用五分钟的到期时刻。Worker 每次提交前检查到期时刻和当前缓存的验证码，验证码失效即记为 `Failed` 并停止自动重试。普通通知短信省略该字段

TaskService 不读取当前 HTTP 用户上下文。任务代表某个用户继续执行时，应由 WebAPI 入队端从可信认证上下文取得 `actorUserId`，写入任务参数并继续传给 Application Service；真正的系统任务调用允许系统身份的方法时传入 `null`，不要使用 `0` 伪造用户身份

## 定时任务

### 声明无参数任务

```csharp
[ScheduleTask(Name = "Product.Sync", Cron = "0 0/5 * * * ?", SkipIfRunning = true)]
public async Task SyncAsync()
{
    await productService.SyncAsync();
}
```

| 参数 | 说明 |
|---|---|
| `Name` | 必填，建议使用 `领域.动作`。漏写、为 `null`、空串或纯空白时，Worker 初始化会报错并指出声明方法。同一业务模块的带参和无参定时任务共用名称，重名时会列出两个冲突的方法 |
| `Cron` | 包含秒的 Cron 表达式 |
| `SkipIfRunning` | 设为 `true` 时，上一次执行尚未结束就跳过本次触发，随后按下一个 Cron 触发点调度 |

定时任务只接受同步 `void`、`Task` 和 `Task<T>`。调度器等待异步任务完成，忽略 `Task<T>` 的业务结果，包括 `null`。如果方法返回的任务对象本身为 `null`，调度器会记录本次执行错误，后续仍按 Cron 调度。其他声明返回类型（包括 `async void` 和 `ValueTask`）会在 Worker 初始化时被拒绝，错误信息包含任务名、方法签名和实际返回类型

`SkipIfRunning` 只防止同一个 TaskService 进程内的任务重入。部署多个 TaskService 实例时，每个实例都会独立触发定时任务。分布式锁限制并发，但不消除释放锁后另一副本的重复调用；需要同一触发批次只产生一次业务结果时，应按批次标识实现持久化幂等，或只部署一个负责该任务的实例

### Cron 格式

Cron 使用 6 个必填字段和 1 个可选年份字段：

```text
秒 分 时 日 月 星期 [年]
```

秒、分的取值范围为 0–59，时为 0–23，日为 1–31，月为 1–12，星期为 1–7（1 表示星期日），年份为 1970 至当前年份加 100。单值、列表中的每项和范围的两个端点都按所属字段校验。`*` 匹配该字段的所有取值

例如：

```text
0/10 * * * * ?    每 10 秒
0 0/5 * * * ?     每 5 分钟
0 0 2 * * ?       每天 02:00
0 0 9 ? * MON-FRI/2   每周一、三、五 09:00，等价于 0 0 9 ? * 2-6/2
0 0 9 1 JAN/3 ?   每年 1、4、7、10 月 1 日 09:00，月份字段也可以写成 1/3
```

`/` 后的步长必须是正整数，例如 `0/10` 表示从 0 开始每隔 10 个单位触发一次。“日”和“星期”不能同时指定具体规则，其中一个应使用 `?`。触发时间按 TaskService 所在机器的本地时区计算。时钟拨快时跳过不存在的本地时间，回拨时同一本地时间只在第二次出现时触发

在“日”字段使用 `nW` 可选择当月最接近第 n 日的周一至周五。含 `W` 的日字段不能使用逗号列表。若当月没有第 n 日，则以月末为基准，调整后的日期始终在当月。例如 `0 0 9 31W MAR ?` 在每年 3 月的最后一个工作日 09:00 触发

星期字段中的 `FRI#2` 表示每月第二个周五。含 `#` 时只能指定一个星期。如果需要每周一和每月第二个周五触发，分别配置两条规则

单个星期名称的跨周间隔（如 `FRI/2`）必须单独使用。`MON-FRI/2` 是范围步长，可以与其他星期放在同一列表中

### 声明带参数任务

定时任务可以无参数，也可以声明一个业务参数。声明两个及以上参数时，Worker 初始化会报错，并列出任务名和方法签名。带参任务示例：

```csharp
[ScheduleTask(Name = "Product.SyncByTenant", Cron = "0 0 * * * ?", SkipIfRunning = true)]
public Task SyncByTenantAsync(TenantTaskParameter parameter)
{
    return productService.SyncAsync(parameter.TenantId);
}
```

配置同步服务会为带参任务创建模板，启动条件见下文“非 Debug 模式”。模板同步后，即可在管理后台创建可执行的任务实例

在后台“定时任务配置”中，点击“带参模板”行的“新增带参任务”会预选该任务。填写实例参数、设置启用状态并保存即可创建实例。Cron 留空时使用任务特性声明的默认值

每条实例记录需要：

- `Name` 与特性中的任务名称一致
- `Parameter` 是可以反序列化为方法参数类型的 JSON
- 可选地覆盖 `Cron`
- `IsEnable = true`

实际运行时名称为 `<Name>:<TaskSetting.Id>`，因此同一个带参数方法可以有多份独立配置

非 Debug 模式下，声明带参方法即可启动配置同步与调度等待。新建并启用的实例会动态加入执行，并继承特性中的 `SkipIfRunning`。模板保留参数标识不可编辑；无参定义不能通过修改参数变成带参实例

## 队列任务

### 声明消费者

```csharp
[QueueTask(Name = "Message.SendEmail", Semaphore = 4)]
public Task SendEmailAsync(SendEmailDto parameter)
{
    return messageService.SendEmailAsync(parameter);
}
```

| 参数 | 说明 |
|---|---|
| `Name` | 本业务模块内唯一的队列名称，生产者入队时必须完全一致。漏写、为 `null`、空串或纯空白时，Worker 初始化会报错并指出声明方法 |
| `Semaphore` | 该任务在所有 TaskService 实例上的允许并发数，默认 `1`。特性中设置为零或负数时，Worker 初始化会报错，提示任务名、方法和配置值 |

队列任务可以无参数，也可以声明一个可 JSON 序列化的参数。声明两个及以上参数时，Worker 初始化会报错，并列出任务名和方法签名。注册时只接受同步 `void`、`Task` 和 `Task<T>`。声明为 `async void`、`ValueTask` 或其他返回类型时，Worker 初始化会报错，列出任务名、方法签名和实际返回类型

声明为 `Task` 或 `Task<T>` 的队列方法必须返回有效的任务对象。返回 `null` 会进入失败重试流程；`Task<T?>` 正常完成时，业务结果可以为 `null`

### 从业务代码入队

业务宿主先注册本库上下文及其工厂、共享 `IdService`，再通过 `AddQueueTaskDatabase<DatabaseContext>()` 注册本库能力，Application 注入 `QueueTaskProducer<DatabaseContext>`。上下文需包含任务模型及映射，完整接入见 [模块上下文](DatabaseModules.md#模块上下文)。该注册不启动 Worker，组合宿主可为不同具体上下文分别注册：

```csharp
long taskId = await queueTaskService.CreateSingleAsync(
    "Message.SendEmail",
    sendEmailDto,
    planTime: null,
    callbackName: null,
    callbackParameter: null);

```

`CreateSingleAsync` 在抑制外层环境事务的范围内创建、保存并释放本模块新上下文，返回任务 ID；调用方回滚不会撤销这条任务

参数校验、序列化和保存失败统一抛出异常，由应用边界处理，不吞异常返回 false

需要让业务数据和队列记录在同一事务提交时，使用 `Create`：

```csharp
await using var transaction = await db.Database.BeginTransactionAsync();

// 修改业务数据
queueTaskService.Create("Message.SendEmail", sendEmailDto);

await db.SaveChangesAsync();
await transaction.CommitAsync();
```

`Create` 要求当前 `DatabaseContext` 已经开启显式事务，否则会抛出异常

`planTime` 使用 `DateTimeOffset`，可直接传入带时区偏移的时间，入队时按同一时刻转为 UTC 保存。留空表示尽快执行，早于当前时刻的计划时间会被拒绝

### 回调任务

创建任务时可以指定另一个队列任务作为回调：

```csharp
long taskId = await queueTaskService.CreateSingleAsync(
    "Product.Rebuild",
    productId,
    callbackName: "Product.RebuildCompleted",
    callbackParameter: null);

```

当主任务成功且没有未完成子任务时，系统写入回调队列记录。显式提供的 `callbackParameter` 优先。省略该参数时，声明为 `Task` 的方法只等待完成，声明为 `Task<T>` 的方法将非空结果按普通入队参数的 JSON 规则写入回调。回调方法的参数类型应能直接反序列化该结果

无需回调时省略 `callbackName` 或传 `null`，同时省略 `callbackParameter` 或传 `null`。指定回调时，名称必须对应一个已启用的 `[QueueTask]` 方法。两个入队入口都会拒绝空字符串和纯空白的回调名

### 在任务内部创建子任务

TaskService 内部的任务类使用 `TaskService.Core.QueueTask.QueueTaskService`。它包装选定模块的生产者，并提供 `isChild` 参数：

```csharp
await queueTaskService.CreateSingleAsync(
    "Product.BuildPart",
    partId,
    callbackName: null,
    callbackParameter: null,
    isChild: true);
```

`isChild: true` 会把新任务关联到当前正在执行的队列任务。父任务的回调会等待其子任务全部成功后再创建。该参数只能在队列任务执行上下文中使用，否则因缺少 `CurrentTaskId` 而抛出异常

业务服务使用按具体上下文绑定的生产者，任务执行范围使用 Worker 包装服务，二者复用相同的校验和失败契约。事务入队必须和业务使用同一个 Scoped 写上下文，仅类型或连接相同不足以保证原子提交

父任务、子任务和回调始终位于本库。完成状态与回调入队在数据库事务中提交，父任务自身与全部子树成功后才生成回调记录；重复完成不重复入队回调。这不保证任务的外部业务副作用恰好执行一次。向另一模块发起工作时调用其契约，不传递本库父任务身份

## 启用任务

仅添加特性并不代表任务会立即运行。非 Debug 模式由 `TaskSetting.IsEnable` 控制，Debug 模式由控制台选择临时启用

### Debug 模式

Debug 启动后，控制台会列出发现的队列任务和定时任务。输入序号并回车即可在当前进程中启用，再次输入可继续启用其他任务

Debug 模式下，管理端的配置变更通知和周期同步均不会改变本次调试进程的启用状态

### 非 Debug 模式

后台服务在初始化完成后同步一次 `TaskSetting`，将数据库配置应用到当前实例：

- 新发现的任务会写入配置表，默认不启用
- 队列任务可从数据库覆盖 `Semaphore`
- 定时任务可从数据库覆盖 `Cron`
- `IsEnable` 决定任务是否执行

定时任务首次被扫描为启用时，从当前时间计算下一个 Cron 触发点。例如每分钟整点运行的任务在 09:59:58 首次被扫描为启用，下一个触发点就是 10:00:00

通过管理后台或 Admin.WebAPI 的 `Operations` 接口修改配置、新建带参定时任务实例后，Admin.WebAPI 发布无参数事件 `TaskSetting.Changed`。接口返回成功表示配置已保存。收到通知的 TaskService 实例会重新读取各自绑定的任务库，并应用本实例的任务配置。连续通知可以合并，同步期间收到的通知会触发下一轮同步

自定义任务宿主应先调用 `AddTaskWorker<TContext>(taskTypes)`，再调用 `AddRedisEventBus` 或 `AddDatabaseEventBus`，以便 EventBus 发现配置变更监听。宿主与 Admin.WebAPI 需要使用相同的事件后端、存储目标和 `Scope` 才能互通。参见 [EventBus 配置](EventBus.md#1-确认配置)

每轮结束后，即使没有收到通知，后台服务也会在等待 60 秒后重新读库。直接改库或广播发布失败时，配置仍会通过周期同步生效

`Semaphore` 保存为 `null` 时恢复任务特性声明的并发值；Cron 保存为 `null`、空串或空白时统一使用任务特性声明的默认表达式，包括带参实例。非空 Cron 在保存前按调度使用的同一语法校验，无效配置不会写入数据库

有效的 Cron 没有后续触发点时，该实例正常结束调度并保留启用状态。同步相同的 Cron 会保留结束状态。启用的实例收到不同的 Cron 后，从调度器读到新配置的当前时间开始计算

运行中遇到无效的 Cron 配置时，只暂停当前进程中的该任务并报告错误，其他任务继续调度。后续配置同步会重新应用启用状态，修正配置后即可恢复。Debug 下由控制台重新启用

配置同步与动态实例的启动规则：

- 配置同步服务在存在队列、无参定时或带参定时定义时运行；多副本并发补充定义由数据库唯一约束协调，不覆盖管理端已有配置
- 仅有带参定义而暂无实例时，调度服务继续等待后续新增实例，不需要重启

### PostgreSQL 分区自动维护

PostgreSQL 分区维护由 Repository.Core 的显式后台服务负责，不属于 TaskService 的队列任务或定时任务，也不写入 `TaskSetting`

宿主通过 `AddPartitionMaintenance<TContext>(databaseIdentity, lockServiceKey)` 明确注册该服务，启动完成前检查一次，此后每 10 分钟检查。`Client.WebAPI` 和 `Admin.WebAPI` 也会承载同一服务，多宿主和多实例由分布式锁协调。完整行为见 [PostgreSQL 分区表](PostgreSqlPartitionTable.md)

## 队列执行和失败处理

- 执行器每秒扫描可执行记录
- 创建未满 1 秒的记录暂不领取
- `Semaphore` 同时限制当前实例和通过 Redis 锁协调的跨实例并发
- 任务通过数据库 Worker 标识和 5 分钟租约领取，执行期间自动续期数据库租约和分布式锁
- 单条队列任务自动执行最多 3 次，手动重试可重置计数
- 任务方法抛出 `NonRetryableQueueTaskException` 表示本次失败应直接记为 `Failed`，保留实际执行次数
- 异常后回到 `Pending` 的任务，按上次执行开始时间 `LastTime` 加 `5 × Count` 分钟判断重试资格：第一次开始后超过 5 分钟、第二次开始后超过 10 分钟；不是从失败时刻重新计时，长任务失败后可能在下一轮扫描就符合条件
- 实际领取还受计划时间、并发名额和扫描时机影响；已过期的 `Running` 租约按恢复分支处理，不等待上述退避间隔
- 第三次执行异常被执行器捕获并成功保存状态后，标记为 `Failed`
- 第三次执行期间进程退出或无法收尾，租约到期后由该任务的后续扫描标记为 `Failed`，不再自动执行第四次；任务类型需仍由启用的 Worker 扫描，关闭的任务可通过管理端人工处理
- 可在管理后台手工重试未成功的任务。任务仍持有有效执行租约时，须等租约结束后再重试

队列消费可能因租约恢复、进程终止或外部故障发生再次执行，任务实现应尽量保持幂等。不要只依赖“正常情况下执行一次”来保证数据正确性

Redis 并发锁失效时，已经开始的业务仍继续执行，数据库租约在可以续期时继续保持；并发锁不再续期，其他实例可能获得新的名额。因此 `Semaphore` 不保证锁失效期间仍严格限制全局并发，业务一致性需要幂等或数据库约束保障

## 任务追踪与指标

任务观测默认关闭。内置宿主按 [OpenTelemetry 配置](Observability.md#从本机开始) 启用后，框架在任务实际执行时记录节点，无需给任务方法添加 `[Trace]`。下列键均相对于 `OpenTelemetry`，由总开关及对应的 `Tracing:Enabled` 或 `Metrics:Enabled` 控制。

| 配置项 | 作用 |
|---|---|
| `Tracing:QueueTask:Enabled` | 在生产端记录 `QueueTask.Enqueue`，在 Worker 记录 `QueueTask.Execute` |
| `Tracing:QueueTask:PropagateContext` | 两端都开启时，通过业务库的 [QueueTaskTrace](RepositoryTool.md#追踪附表) 接续原链路。关闭后独立追踪，不访问附表 |
| `Tracing:ScheduleTask:Enabled` | 每次实际调度创建独立的 `ScheduleTask.Execute` 根节点 |
| `Metrics:QueueTask`、`Metrics:ScheduleTask` | 分别统计队列和定时任务，不依赖链路采样 |

### 自定义 Worker 的注册顺序

先注册模块队列，再注册执行器。`AddTaskWorker` 沿用首次注册的队列追踪设置，三个可选参数省略时均为 `false`。下例中的 `telemetry` 来自[宿主启动配置](Observability.md#新宿主接入)，`taskTypes` 是宿主选定的任务类型，完整示例见 [TaskService](../Presentation/TaskService/Program.cs)。

```csharp
services.AddQueueTaskDatabase<DatabaseContext>(
    tracing: telemetry.TraceQueue,
    propagateContext: telemetry.Tracing.QueueTask.PropagateContext);

services.AddTaskWorker<DatabaseContext>(taskTypes,
    traceScheduleTasks: telemetry.Enabled && telemetry.Tracing.Enabled && telemetry.Tracing.ScheduleTask.Enabled,
    measureQueueTasks: telemetry.Enabled && telemetry.Metrics.Enabled && telemetry.Metrics.QueueTask,
    measureScheduleTasks: telemetry.Enabled && telemetry.Metrics.Enabled && telemetry.Metrics.ScheduleTask);
```

### 追踪关系与保留期

- 事务入队仍由调用方保存并提交。追踪记录与任务在同一事务中写入。可恢复的附表写入错误通过保存点隔离，连接中断或主事务失败仍按原规则处理。
- 延迟执行、自动重试、手工重试和租约恢复都沿用原入队来源，每次尝试有独立的 `SpanId`。无法恢复有效上下文时，执行节点独立开始链路。
- 子任务接续创建它的执行节点。最后一个子任务触发父任务回调时，回调入队接续父任务的原始入队节点，并通过 Span Link 关联实际触发者。
- 任务仍可能执行、重试或等待子任务完成时，应保留对应的附表记录。自行物理清理历史任务时，请按同一批任务 ID 一并清理。

### 查看任务指标

`NetEngine.Tasks` 提供 `netengine.task.executions`（执行次数）、`netengine.task.duration`（耗时，秒）和 `netengine.task.retries`（本轮尝试次数大于 1 的执行次数）。手工重试会重置执行计数，之后的首次执行按本轮第一次统计。

按 `netengine.task.name`（声明名）、`netengine.task.type`（`queue` 或 `schedule`）和 `netengine.task.result`（`success`、`error` 或 `canceled`）聚合。带参定时任务按模板名统计，不按配置实例编号拆分。

`TimeoutException` 以及直接包装它的 `OperationCanceledException`（包括 `TaskCanceledException`）计为 `error`，其他取消异常计为 `canceled`。该分类只影响观测结果，不决定队列是否重试。

## 停机

宿主开始停止时，队列领取和定时调度同时停止，不等待其他后台服务先完成停机。已开始的任务在宿主停机期限内继续执行、释放作用域并完成队列状态及回调入库，队列在此期间保持续租

超过停机期限后，队列停止续租和新的收尾提交，未完成记录由后续 Worker 在租约到期后恢复或标记失败。框架不能强制终止已经进入的业务方法，也不保证撤销它已产生的副作用；需给宿主足够的正常收尾时间，业务仍需处理重复执行

## 新增任务检查清单

- 任务类是否位于 TaskService 宿主可加载范围、声明为 `public` 并直接继承 `TaskBase`
- `Name` 是否在本业务模块的同类任务定义中唯一，生产者和消费者是否完全一致
- 是否避免了 `async void` 和多个方法参数
- 参数是否可以从入队 JSON 或 `TaskSetting.Parameter` 正确反序列化
- 队列任务是否根据实际下游容量设置了 `Semaphore`
- 重复执行是否安全，涉及多步数据修改时是否使用事务
- 回调任务与子任务是否也已声明并启用
- TaskService 的 PostgreSQL 和 Redis 配置是否正确
- 代表用户执行的任务是否通过任务参数传递可信 `actorUserId`
- Debug 时是否在控制台启用，非 Debug 时是否在任务配置中启用

## 管理与模块绑定

`QueueTaskManagement<TContext>` 提供本模块队列列表、手工重试和 TaskSetting 管理；应用层负责 DTO 转换、鉴权和操作人身份传入。查询与状态判断使用主库，管理能力不启动消费和配置同步。各模块可以注册自己的管理服务，不通过运行时连接串或全局默认服务选择任务库

同一任务名称的队列配置、无参定义或带参模板只允许一条有效记录，实际带参实例可以多条。配置修改不允许改变定义与实例的身份；新增带参实例必须有对应模板。跨模块事务和 Redis 配置见 [业务模块接入](DatabaseModules.md)
