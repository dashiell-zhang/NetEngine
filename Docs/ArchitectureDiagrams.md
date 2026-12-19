# NetEngine 框架架构设计图

**解决什么问题**　要查清一次请求经过哪些组件、最终读写哪个数据库，可以从这里的分层图、调用图和数据流图逐步定位。每张图都标明箭头含义，方便区分项目引用和实际运行时的调用方向。

**场景示例**　后台已保存任务配置，但某台 Worker 仍按旧时间运行。先看[任务流程图](#41-创建到执行的流程)，确认它从哪个库读取 `TaskSetting`，再看[广播图](#62-跨进程广播事件)，核对它与管理端是否使用同一个事件后端和 `Scope`。

图中用户模块和订单模块用于说明多业务场景。可在支持 Mermaid 的 Markdown 预览器中查看这些图。各层的职责和依赖约束见[架构与项目边界](Architecture.md)。

## 1. 整体分层

下图的实线箭头表示主要代码依赖方向，省略 NuGet 包和部分公共依赖。宿主负责把应用服务、数据库及基础设施组装起来

```mermaid
flowchart TB
    subgraph Presentation["Presentation：宿主与表现层"]
        AdminUI["Admin.App<br/>Blazor WebAssembly"]
        APIs["Admin.WebAPI / Client.WebAPI"]
        WorkerHost["TaskService<br/>任务宿主"]
        Receiver["Observability.Server<br/>独立 OTLP 接收端"]
    end

    subgraph ProjectCore["ProjectCore：公共宿主能力"]
        WebCore["WebAPI.Core<br/>认证、中间件、过滤器、健康检查管线"]
        TaskCore["TaskService.Core<br/>初始化、调度、任务执行"]
    end

    subgraph Application["Application：业务逻辑与契约"]
        AppServices["Application.Service<br/>按需接入 Service.LLM / Service.Payment / Service.SMS"]
        Models["Application.Model<br/>请求、响应与共享模型"]
        Contracts["Application.Interface<br/>WebAPI 与任务宿主的应用契约"]
    end

    Repo["Repository<br/>当前业务模型、上下文与任务表映射"]
    Queue["Infrastructure/QueueTask.Database<br/>队列与任务配置存储"]
    Events["Infrastructure/EventBus<br/>事件广播"]
    TraceCore["Infrastructure/Observability.Core<br/>消息追踪与 W3C 上下文传播"]
    Telemetry["Infrastructure/Observability<br/>OpenTelemetry 注册与 OTLP 导出"]
    ObservationStore["Infrastructure/Observability.Database<br/>观测数据读写与保留"]
    DbCore["Infrastructure/Repository.Core<br/>公共 EF / PostgreSQL 机制"]
    Infra["其他 Infrastructure 组件<br/>日志、锁、ID、文件、短信、LLM"]

    AdminUI --> Models
    APIs --> WebCore
    APIs -->|应用调用| Contracts
    APIs -->|注册与组装| AppServices
    WorkerHost --> TaskCore
    WorkerHost -->|应用调用| Contracts
    WorkerHost -->|注册与组装| AppServices
    APIs -->|注册与组装| Repo
    APIs -->|注册与组装| Infra
    WorkerHost -->|注册与组装| Repo
    WorkerHost -->|注册与组装| Infra
    AppServices -->|业务持久化| Repo
    AppServices --> Models
    AppServices -->|实现或使用| Contracts
    Contracts --> Models
    AppServices --> Infra
    AppServices -->|发布事件| Events
    WebCore --> Models
    WebCore --> Telemetry
    WorkerHost --> Telemetry
    Receiver --> ObservationStore
    AppServices -->|管理端观测查询| ObservationStore
    ObservationStore --> DbCore
    TaskCore --> Queue
    TaskCore -->|订阅配置变更| Events
    Events --> TraceCore
    Queue --> TraceCore
    Repo --> Queue
    Repo --> DbCore
    Queue --> DbCore
```

`Application.Service`、`Application.Service.LLM` 和 `Application.Service.Payment` 使用当前业务 Repository；`Application.Service.SMS` 主要依赖短信抽象及应用模型。图中合并显示应用项目，不表示每个项目都依赖所有能力

ProjectCore 不引用具体业务 Repository 或具体 Application.Service。任务执行器调用宿主选定的任务类型，任务方法再调用应用服务。Infrastructure 不反向引用具体业务 Repository 或 ProjectCore

`Admin.App` 还复用 Common 和进程内锁等客户端能力；服务端 Redis 锁不能与浏览器中的进程内锁视为同一种协调范围

## 2. 请求与业务调用

下图表示运行时调用方向。客户端通过 HTTP 调用 API；Controller 负责请求适配和身份传递，应用服务负责业务用例

```mermaid
flowchart LR
    UI["Admin.App / 其他客户端"] -->|HTTP| Pipeline["WebAPI 中间件、认证与过滤器"]
    Pipeline --> Controller["Controller"]
    Controller -->|DTO 与可信身份参数| Contract["Application.Interface<br/>应用服务契约"]
    Contract -->|宿主注册的实现| Service["应用服务"]
    Service -->|写入及强一致查询| Write["DatabaseContext"]
    Service -->|允许最终一致的查询| Read["ReadDatabaseContext"]
    Write --> Primary[("业务主库")]
    Read --> ReadTarget[("业务读取目标")]
    Service --> External["文件 / 短信 / LLM 等基础设施"]
    External --> Providers["外部服务提供方"]
```

应用服务不从 HTTP 上下文直接读取当前用户；Controller 将 `actorUserId` 等参数明确传入。TaskService 也通过应用服务执行用例，身份来自明确的任务参数或系统调用约定

读上下文复用对应写模型，默认不跟踪实体，读取连接追加默认只读事务配置。未配置独立读连接时可回退主库；配置副本后，保存成功不代表副本已同步。数据库权限仍由数据库账号和目标节点决定

相关用法：[WebAPI](WebAPI.md)、[数据库读写分离](DatabaseReadWriteSeparation.md)、[LLM](LLM.md)

## 3. 数据模型与存储归属

下图表示模型与存储关系。业务、日志和事件可共用一个数据库或分别部署。内置 OTLP 接收端使用独立观测库，可与业务库位于同一 PostgreSQL 实例

```mermaid
flowchart TB
    QueueModels["QueueTask.Database<br/>公共 QueueTask / QueueTaskTrace / TaskSetting 模型"]
    Business["Repository.DatabaseContext<br/>业务实体 + 任务表映射"]
    Logger["Logger.Database<br/>LogDatabaseContext / Log"]
    Events["EventBus.Database<br/>EventBusDatabaseContext<br/>EventBusStream / EventBusMessage / EventBusTrace"]
    Observations["Observability.Database<br/>ObservabilityDatabaseContext"]
    Core["Repository.Core<br/>CD / CUD、基础上下文<br/>分区支持、连接注册、健康检查"]
    BusinessDb[("业务存储<br/>业务表、QueueTask、QueueTaskTrace、TaskSetting")]
    LogDb[("日志存储<br/>Log")]
    EventDb[("事件存储<br/>EventBusStream、EventBusMessage、EventBusTrace")]
    ObservationDb[("观测库<br/>TelemetryLog、TelemetrySpan、TelemetryMetric")]

    QueueModels -->|映射到| Business
    Business -.->|复用机制| Core
    Logger -.->|复用机制| Core
    Events -.->|复用机制| Core
    Observations -.->|复用机制| Core
    Business -->|读写| BusinessDb
    Logger -->|读写| LogDb
    Events -->|读写| EventDb
    Observations -->|读写| ObservationDb
```

| 能力 | 归属与用途 |
|---|---|
| 业务 Repository | 拥有本模块业务实体和上下文，映射本模块使用的任务表 |
| Repository.Core | 提供公共机制，不拥有具体业务表，也不决定各模块连接哪个数据库 |
| QueueTask.Database | 提供公共任务模型、泛型生产者、存储和管理能力，使用宿主指定的业务上下文 |
| Logger.Database | 拥有 Log 模型、写入与查询上下文，对外提供组件入口 |
| EventBus.Database | 管理广播位置、消息和追踪附表。三种实体都继承 CD，使用普通表 |
| Observability.Database | 独立管理三类观测数据的按日分区和保留期，不读写 Logger.Database 的 Log 表 |

`AddPostgreSqlContext<TContext>` 按具体上下文配置固定连接、迁移历史表和可选分区支持。内部使用 `UseNpgsql(connectionString)`，数据源及连接池交给 Npgsql 提供程序管理，不保证每个上下文类型独占连接池

分区表保存适配和维护由 Repository.Core 提供。各写模型负责自己的分区声明，宿主显式注册对应维护服务；共享物理表的维护者必须使用一致的协调锁目标

相关用法：[业务模块与数据库接入](DatabaseModules.md)、[PostgreSQL 分区表](PostgreSqlPartitionTable.md)

## 4. QueueTask 与 TaskSetting

### 4.1 创建到执行的流程

下图表示运行时的数据流和调用关系。`TContext` 由注册及构造函数注入明确选择，不按任务名称动态选择数据库

```mermaid
flowchart LR
    App["应用服务"] --> Producer["QueueTaskProducer&lt;TContext&gt;"]
    Producer -->|Create：交给业务保存<br/>CreateSingleAsync：独立保存| QueueTable[("TContext 对应的 QueueTask 表")]
    Admin["管理端任务配置服务"] -->|保存配置| Settings[("同一存储中的 TaskSetting 表")]
    Admin -->|保存后发布变更通知| Bus["EventBus"]
    Bus -.->|唤醒非 Debug 实例同步| Core["TaskService.Core"]
    Settings -->|同步启用、Cron、并发等配置| Core
    QueueTable -->|按任务名称候选查询与领取| Core
    Core -->|创建执行作用域并调用| Task["宿主显式选择的任务方法"]
    Task -->|通过应用接口触发用例| Contract["Application.Interface"]
    Contract -->|宿主注册的实现| Business["应用服务实现"]
    Core -->|续租、完成、失败与回调入队| QueueTable
```

`TaskSetting` 同时服务队列任务及定时任务。定时调度按 Cron 触发选定的任务方法，不要求每次定时触发都先写一条 QueueTask

### 4.2 事务入队

下图表示 `Create` 的调用顺序。业务修改和任务记录使用同一作用域的同一个业务上下文

```mermaid
sequenceDiagram
    participant App as 应用服务
    participant Db as 业务 TContext
    participant Producer as QueueTaskProducer
    participant Store as 业务数据库
    App->>Db: BeginTransactionAsync
    App->>Db: 添加或修改业务实体
    App->>Producer: Create(任务名, 参数)
    Producer->>Db: 添加 QueueTask 实体
    Note over Producer,Db: Create 不调用 SaveChanges，也不提交事务
    App->>Db: SaveChangesAsync
    Db->>Store: 保存业务变更与任务记录
    opt 开启队列传播且有有效的追踪上下文
        Db->>Store: 在同一事务内写入 QueueTaskTrace
    end
    App->>Db: CommitAsync
    Db->>Store: 提交事务
```

`CreateSingleAsync` 则通过同类型上下文工厂创建新实例，抑制调用方环境事务并独立保存。它写入的仍是该类型配置的目标库，但不会随着调用方业务事务回滚

### 4.3 多个上下文的目标选择

```mermaid
flowchart TB
    UserProducer["QueueTaskProducer&lt;UserDatabaseContext&gt;"] --> UserContext["UserDatabaseContext 的连接与表映射"]
    OrderProducer["QueueTaskProducer&lt;OrderDatabaseContext&gt;"] --> OrderContext["OrderDatabaseContext 的连接与表映射"]
    UserContext -->|不同实际目标时| UserDb[("用户库的 QueueTask")]
    OrderContext -->|不同实际目标时| OrderDb[("订单库的 QueueTask")]
    UserContext -.->|同库、同 schema、同表映射时| Shared[("共享 QueueTask / QueueTaskTrace / TaskSetting")]
    OrderContext -.->|同库、同 schema、同表映射时| Shared
```

上图实线与虚线表示两种配置选择，不是一次创建同时写入多个目标

同库同表时可以接受共享队列，但应遵守以下约定：

- 独立业务使用不同任务名称，例如 `User.SyncProfile`、`Order.CloseExpired`；Worker 按名称领取任务，TaskSetting 的定义也按类别和名称识别
- 同一物理任务表只由一个明确的迁移入口管理，不能让两套迁移分别创建和修改同一张表
- 管理查询可以看到共享表中的双方任务，任务名称区分不等于访问权限隔离
- 不同上下文实例不会因连接相同而自动共享事务；需要协调同名任务并发的 Worker 副本使用一致的锁配置

一个 API 进程可以注册多个 `QueueTaskProducer<TContext>`。一个 Worker 进程只通过 `AddTaskWorker<TContext>(taskTypes)` 选择一个任务存储及执行类型集合；需要独立消费两个任务库时分别部署 Worker

相关用法：[TaskService](TaskService.md)

## 5. 默认缓存、锁与共享协调

下图表示服务解析及资源连接。Redis 节点按用途区分，不要求它们位于不同服务器

```mermaid
flowchart TB
    Callers["应用服务 / 自动代理 / HTTP 过滤器"] --> Cache["默认 IDistributedCache"]
    Callers --> Lock["默认 IDistributedLock"]
    Worker["任务 Worker / 业务分区维护"] --> Lock
    Cache --> BusinessRedis[("宿主业务 Redis<br/>redisConnection")]
    Lock --> BusinessRedis
    Id["宿主唯一 IdService"] --> IdRedis[("共享节点协调 Redis<br/>idRedisConnection")]
    LogMaintenance["日志分区维护"] --> LogLock["日志维护专用锁"]
    LogLock --> LogRedis[("共享维护 Redis<br/>logRedisConnection")]
```

每个宿主集中注册一次默认缓存和锁，业务服务直接注入默认接口。用户、订单等同进程业务通过具体 key 区分，例如 `User:Profile:123`、`Order:Submit:456`。需要协调同一资源的操作使用相同 key，不需要业务模块标识或程序集依赖声明

不同宿主可以通过 Redis 地址、库编号和前缀隔离默认业务资源。ID 及共享日志维护继续显式选择共同协调目标：写入共同唯一性范围的 ID 生成实例共用节点分配范围；维护同一张日志分区表的实例竞争同一把维护锁

ID 节点分配、续期及租约失效检查独立于普通业务缓存。共享 Redis 连接本身不替代节点所有权校验。相关用法：[分布式锁](DistributedLock.md)、[ID 生成器](IdentifierGenerator.md)

## 6. 日志、事件与可观测性

### 6.1 数据库日志

箭头表示日志写入与查询流程

```mermaid
flowchart LR
    Logging["ILogger 调用"] --> Buffer["有界内存缓冲"]
    Logging -.->|按类别和级别过滤| OTLP["OpenTelemetry Logs → OTLP 接收端"]
    Buffer --> Spool["后台落盘<br/>进程独立缓冲目录"]
    Spool --> Writer["后台批量入库<br/>LogDatabaseContext"]
    Writer --> LogDb[("日志写库 / Log 表")]
    Admin["OperationsController"] --> Contract["ILogManageService<br/>应用查询契约"]
    Contract -->|管理宿主显式注册| Service["LogManageService<br/>请求与结果 DTO 转换"]
    Service --> Query["组件 LogQueryService<br/>ReadLogDatabaseContext"]
    Query --> ReadDb[("日志读取目标<br/>可回退日志写库")]
    Clear["LogClearTask"] -->|按 Project 与保留时间清理| LogDb
```

[OpenTelemetry](Observability.md) 直接订阅宿主的日志，不读取数据库日志。一个宿主只配置一个数据库日志写入目标。多个项目可以共用日志库，以 Project 标记来源，清理仅处理当前 Project。日志查询的 Project 是检索条件，调用方仍负责访问控制

数据库日志采用尽力持久化，不参与业务提交，也不保证绝不丢失；不能代替需要和业务原子提交的审计记录。`Logger.LocalFile` 是另一个可选日志组件，与数据库日志内部的缓冲文件不是同一职责

### 6.2 跨进程广播事件

箭头表示事件保存和各运行实例的消费关系。每个宿主按配置选用一个后端

```mermaid
flowchart LR
    App["应用服务"] --> Publisher["IEventPublisher"]
    Publisher --> Backend{"选择事件后端"}
    Backend -->|Redis| Redis[("EventBus.Redis<br/>Redis Streams")]
    Backend -->|Database| Database[("EventBus.Database<br/>Stream / Message / Trace 表")]
    Redis --> Instances["同目标、同 Scope<br/>且已注册监听的运行实例"]
    Database --> Instances
    Instances -->|并发派发| Listeners["订阅同一事件名的 EventSubscribe 监听方法"]
```

EventBus 用于向所有相应运行实例广播通知；QueueTask 用于竞争领取后执行持久化工作。事件发布成功表示写入后端，不表示监听已经完成，也不与业务事务原子提交

需要业务提交后可靠推进的动作，可以先在业务事务内创建 QueueTask，再由 Worker 调用目标服务或发布事件；接收端仍需幂等处理。相关用法：[数据库日志](DatabaseLogger.md)、[事件广播](EventBus.md)

### 6.3 观测上报与查询

实线表示启用采集后的默认上报路径和管理端查询方向，虚线表示可替换的上报路径。每个宿主只选择一个目标。

```mermaid
flowchart LR
    Hosts["Client.WebAPI / Admin.WebAPI / TaskService"] --> SDK["OpenTelemetry SDK"]
    SDK -->|HTTP/Protobuf| Receiver["Observability.Server"]
    Receiver -->|写入与分区维护| Store[("PostgreSQL 观测库")]
    UI["Admin.App"] -->|按权限查询| Admin["Admin.WebAPI / 应用查询服务"]
    Admin -->|只读| Store
    SDK -.->|可选 OTLP 目标| Collector["SigNoz Collector"]
    Collector -.-> ClickHouse[("ClickHouse")]
    SigNoz["SigNoz 面板"] -.->|查询| ClickHouse
```

[采集开关](Observability.md#从本机开始)和[管理端查询](ObservabilityServer.md#管理端接入)独立配置。切换到 [SigNoz](SigNoz.md#接入宿主) 后，新数据在 SigNoz 查看，管理端仍查询原观测库。

## 7. 同进程多业务库与拆分部署

下图表示同进程模块通过普通 C# 接口调用的方式。宿主注册契约的本地实现，调用方通过依赖注入获取接口，不需要框架统一包装调用

```mermaid
flowchart LR
    subgraph Host["组合宿主：同一进程"]
        UserApp["用户模块应用服务"] --> Contract["订单模块契约"]
        Contract -->|宿主注册本地实现| OrderApp["订单模块应用服务"]
        UserApp --> UserRepo["用户 Repository"]
        OrderApp --> OrderRepo["订单 Repository"]
    end
    UserRepo --> UserDb[("用户数据库")]
    OrderRepo --> OrderDb[("订单数据库")]
```

模块间传递请求和结果契约，不传递 EF 实体、IQueryable、数据库连接或事务。是否创建新作用域、开启事务或隔离环境事务，由业务代码明确处理，框架不自动选择。如果 B 已独立提交，A 后续回滚不会撤销 B 的结果；同进程调用不意味着跨库原子事务

拆分为不同进程后，可将本地契约实现替换成 HTTP 或 gRPC 客户端。框架没有提供第二个实际业务模块、通用远程客户端或 `Grpc.Core` 项目，具体通信与失败处理需按业务接入

| 需求 | 当前支持方式 |
|---|---|
| 同进程连接多个业务库 | 每个模块使用独立具体上下文类型和固定连接 |
| 同进程向多个任务库入队 | 注入对应 `QueueTaskProducer<TContext>` |
| 多个上下文共用一套任务表 | 共享存储，任务名称区分业务，单一迁移归属 |
| 各业务独立 Worker | 每个 Worker 选择自己的业务上下文和任务类型 |
| 日志或事件独立部署数据库 | 宿主传入独立连接，分别管理组件迁移 |
| 一个 Worker 消费多个独立任务库 | 当前不支持 |
| 跨模块自动共享事务 | 当前不提供 |

## 8. 编译期生成与运行时注册

下图表示生成过程及生成结果的用途，不表示生成器在每次请求中执行

```mermaid
flowchart LR
    Input["应用接口、实现类与注册特性<br/>后台服务、DbSet 声明"] --> Generator["SourceGenerator.Core<br/>编译期 Analyzer"]
    Generator --> Registration["服务与后台服务注册代码"]
    Generator --> Proxy["方法代理代码"]
    Generator --> Mapping["EF 软删除、JSON、分区映射"]
    Registration --> Host["宿主 BatchRegisterServices<br/>BatchRegisterBackgroundServices"]
    Host -->|安装生成的注册| Container["DI 容器<br/>应用接口 → 实现类型"]
    Explicit["宿主显式注册<br/>ILogManageService → LogManageService"] --> Container
    Consumer["Controller / 请求适配器 / 任务类"] -->|按应用接口解析| Container
    Proxy --> Runtime["SourceGenerator.Runtime<br/>追踪、日志、缓存、重试、并发行为"]
    Mapping --> Context["对应 DbContext 的模型构建"]
```

普通业务项目通过 `Directory.Build.props` 隐式接入生成器及运行时。Infrastructure、Deployment 和生成器自身不参与这套默认引用；Logger.Database、EventBus.Database 和 Observability.Database 为生成自身 EF 映射显式引用 Analyzer

宿主调用 `BatchRegisterServices(traceBusinessMethods: telemetry.TraceMethods)` 时决定是否启用[业务方法追踪](SourceGenerator.md#trace)。关闭业务追踪时，日志、缓存、重试和并发限制仍按各自的特性执行。

应用实现通过 `[RegisterService(typeof(IUserService), Lifetime = ServiceLifetime.Scoped)]` 指定契约，生成接口到实现类型的注册。Controller 和任务类通过接口获取服务；仅管理宿主使用的 `ILogManageService` 在接入日志查询组件后显式注册

日志、事件、Worker 及分区维护等组件通过各自扩展入口显式注册。源码生成的后台注册不能代替这些入口，也不应把组件内部服务重复启动。详细规则见 [源码生成器](SourceGenerator.md)

## 9. 数据库工具与部署

下图表示开发及运维操作流程，不是应用正常请求的一部分

```mermaid
flowchart LR
    SDK["global.json<br/>稳定版 .NET 11.0 SDK"] --> Build["构建解决方案"]
    Config["Repository.Tool/appsettings.json"] --> Tool["Repository.Tool<br/>Configuration / Factories / Scripts"]
    Tool -->|EF 设计时工厂| Migrations["按 Context 生成迁移"]
    Migrations -->|审查后显式 Update-Database| Database[("选定的业务 / 日志 / 事件 / 观测存储")]
    Tool -->|菜单选择上下文| IndexDiff["索引差异 SQL<br/>不自动执行"]
    DeployInput["Deployment 配置与模板"] --> Deploy["Deployment 生成器"]
    Deploy --> Files["Nginx / systemd / env 示例 / 流水线文件"]
    Files -->|由部署流程应用| Hosts["WebAPI / Admin.App / TaskService"]
```

业务、日志、数据库事件和观测库分别拥有自己的迁移入口和历史表，读上下文复用对应写模型，不生成独立迁移。工具默认读取自身配置，不依赖启动 WebAPI；框架普通启动不自动执行数据库迁移

日志和事件与业务共用物理数据库时，仍分别管理各自表集合。多个业务上下文共享 QueueTask / QueueTaskTrace / TaskSetting 的场景，应单独明确这些共享物理表的唯一迁移归属

Deployment 只生成部署文件，不自动连接服务器或安装服务。健康检查由宿主显式注册，它说明相应连接的可访问性，不代表迁移版本、复制延迟或完整业务用例已经验证

相关用法：[数据库工具](RepositoryTool.md)、[部署配置生成器](Deployment.md)、[快速开始](../README.md#快速开始)

## 10. 关键实现入口

| 关注点 | 代码入口 |
|---|---|
| 宿主组装 | [Admin.WebAPI](../Presentation/Admin.WebAPI/Program.cs)、[Client.WebAPI](../Presentation/Client.WebAPI/Program.cs)、[TaskService](../Presentation/TaskService/Program.cs) |
| 应用接口与数据契约 | [Application.Interface](../Application/Application.Interface)、[Application.Model](../Application/Application.Model) |
| 权限路由维护与初始化 | [IAuthorizeMaintenanceService](../Application/Application.Interface/IAuthorizeMaintenanceService.cs)、[AuthorizeMaintenanceService](../Application/Application.Service/AuthorizeMaintenanceService.cs) |
| 任务调用应用接口 | [MessageTask](../Presentation/TaskService/Tasks/MessageTask.cs)、[IMessageService](../Application/Application.Interface/IMessageService.cs)、[ISmsService](../Application/Application.Interface/ISmsService.cs) |
| 业务模型与上下文 | [DatabaseContext](../Repository/DatabaseContext.cs) |
| 公共数据库注册 | [PostgreSqlServiceCollectionExtensions](../Infrastructure/Repository.Core/Extensions/PostgreSqlServiceCollectionExtensions.cs) |
| 任务表映射及入队 | [QueueTaskModelBuilderExtensions](../Infrastructure/QueueTask.Database/QueueTaskModelBuilderExtensions.cs)、[QueueTaskProducer](../Infrastructure/QueueTask.Database/QueueTaskProducer.cs) |
| Worker 的存储与执行范围 | [TaskWorkerServiceCollectionExtensions](../ProjectCore/TaskService.Core/TaskWorkerServiceCollectionExtensions.cs) |
| 缓存和锁的代理使用 | [CacheableBehavior](../SourceGenerator/SourceGenerator.Runtime/Pipeline/Behaviors/CacheableBehavior.cs)、[ConcurrencyLimitBehavior](../SourceGenerator/SourceGenerator.Runtime/Pipeline/Behaviors/ConcurrencyLimitBehavior.cs) |
| 默认及专用 Redis 锁注册 | [ServiceCollectionExtensions](../Infrastructure/DistributedLock.Redis/IServiceCollectionExtensions.cs) |
| 观测注册与消息传播 | [宿主注册](../Infrastructure/Observability/ObservabilityServiceCollectionExtensions.cs)、[Web 请求采集](../ProjectCore/WebAPI.Core/Extensions/WebObservabilityExtensions.cs)、[W3C 上下文](../Infrastructure/Observability.Core/Tracing/W3CTraceContext.cs) |
| 观测接收与查询 | [接收宿主](../Presentation/Observability.Server/Program.cs)、[观测库注册](../Infrastructure/Observability.Database/ObservabilityDatabaseExtensions.cs)、[查询服务](../Application/Application.Service/Observability) |
| 日志接入 | [ILoggingBuilderExtensions](../Infrastructure/Logger.Database/ILoggingBuilderExtensions.cs) |
| 数据库工具配置 | [ToolDatabaseOptions](../Repository.Tool/Configuration/ToolDatabaseOptions.cs) |
