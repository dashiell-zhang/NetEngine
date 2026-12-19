# 源码生成器

**解决什么问题**　每新增一个服务，都要注册接口和实现，还可能要给方法加上缓存、重试或追踪。`SourceGenerator.Core` 在编译时根据特性生成注册代码、方法代理和 EF Core 映射，`SourceGenerator.Runtime` 提供特性和运行时行为。

**场景示例**　[站点编辑服务](../Application/Application.Service/Site/SiteService.cs) 既要限制并发，又要统计一次保存花了多久。在方法上依次声明 `[Trace]` 和 `[ConcurrencyLimit]`，生成器就会把等待并发许可的时间也计入保存耗时。关闭业务追踪后，并发限制仍然生效。

常规业务项目通过根目录 `Directory.Build.props` 自动接入，无需手动引用这两个项目。

## 自动接入范围

默认情况下，仓库内项目会同时获得：

- `SourceGenerator.Core` 的 Analyzer 引用
- `SourceGenerator.Runtime` 的普通项目引用

以下项目会被排除，避免生成器自引用或让独立工具携带不需要的运行时依赖：

- `SourceGenerator.Core` 与 `SourceGenerator.Runtime` 两个项目自身
- `Infrastructure` 目录下的项目
- `Deployment` 目录下的项目

排除的是隐式引用。`Logger.Database`、`EventBus.Database` 和 `Observability.Database` 为生成自身模型映射，显式引用 `SourceGenerator.Core` Analyzer；组件仍通过自己的扩展方法接入，不要求业务宿主替它们扫描或绑定业务 Repository

Debug 构建会把生成源码输出到：

```text
<项目>/obj/Debug/<TargetFramework>/Generated/
```

遇到自动注册或代理行为不符合预期时，先构建目标项目，再检查该目录中的 `.g.cs` 文件和编译诊断

## 自动注册服务

WebAPI 或任务使用的应用服务在实现类上通过 `[RegisterService]` 指定应用接口：

```csharp
[RegisterService(typeof(IUserService), Lifetime = ServiceLifetime.Scoped)]
public class UserService : IUserService
{
}
```

启动项目只调用一次 `BatchRegisterServices`。已接入 [OpenTelemetry](Observability.md#新宿主接入) 的 WebAPI 使用启动阶段取得的配置，将[业务追踪](#trace)开关传给所有参与注册的程序集。

```csharp
builder.Services.BatchRegisterServices(traceBusinessMethods: telemetry.TraceMethods);
```

无需业务追踪的宿主可直接调用 `builder.Services.BatchRegisterServices();`。省略参数时，`[Trace]` 默认关闭，其他代理行为保留。

该方法会聚合当前启动项目及其引用程序集生成的服务注册代码。上例生成 `AddScoped<IUserService, UserService>()`，调用方注入 `IUserService`；接口位于 `Application.Interface`，实现位于应用服务项目

### 服务类型选择规则

未显式指定服务类型时：

- 没有直接实现的业务接口：按自身类型注册
- 只有一个直接实现的业务接口：按该接口注册
- 有多个直接实现的业务接口：生成 `RegisterService001` 编译错误，必须显式选择

显式指定接口：

```csharp
[RegisterService(typeof(IUserService), Lifetime = ServiceLifetime.Scoped)]
public class UserService : IUserService
{
}
```

指定的服务类型必须是实现类自身或其实现的接口

WebAPI 与任务宿主使用的应用服务在 `Application.Interface` 声明契约，实现类按上例显式指定接口注册。Controller、权限适配器、请求处理器、任务类及其他依赖该服务的构造函数使用相同接口，不额外注册具体类来维持旧的注入方式。接口注册不会自动为实现类的所有方法启用代理；需要行为拦截时，继续按下面的 AutoProxy 规则声明实现及方法特性

`IDisposable` 和 `IAsyncDisposable` 不参与业务接口选择，同时直接声明父子接口时只保留更具体的接口。仅实现释放接口的服务仍按自身类型注册

### 生命周期和 Keyed Service

`Lifetime` 默认是 `Transient`，可设置为 `Singleton` 或 `Scoped`

```csharp
[RegisterService(Lifetime = ServiceLifetime.Singleton, Key = "primary")]
public class PrimaryClock : IClock
{
}
```

`Key` 接受单个键值，例如 `"primary"`。传入数组会在该参数上报 `RegisterService006` 编译错误。消费方通过 .NET keyed DI API 按键获取对应实例

## 自动注册后台服务

继承 `BackgroundService` 的非抽象类会被后台服务生成器发现，不需要额外特性：

```csharp
public class DataSyncBackgroundService : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return Task.CompletedTask;
    }
}
```

启动项目调用：

```csharp
builder.Services.BatchRegisterBackgroundServices();
```

该方法聚合各程序集生成的后台服务注册入口。自动发现面向公开的非抽象后台服务；后台服务不能是开放泛型，并且至少需要一个 `public` 实例构造函数，不满足受支持形态时生成器会给出编译诊断

不要再对同一个后台服务重复调用 `AddHostedService`

任务 Worker、日志、事件及分区维护由各自的 `AddTaskWorker<TContext>`、`AddDatabaseLogger`、`AddRedisEventBus` / `AddDatabaseEventBus`、`AddPartitionMaintenance<TContext>` 显式注册。`BatchRegisterBackgroundServices()` 不能替代这些入口，也不应再次手工注册其内部后台服务

## AutoProxy 方法代理

`[AutoProxy]` 会为服务生成派生代理，由 `[RegisterService]` 生成的 DI 代码在启动时按启用的行为选择实现。下面将日志行为声明在接口上，把重试配置放在实现方法上

```csharp
public interface IProductService
{
    [Logging]
    Task<ProductDto> GetAsync(long id, CancellationToken cancellationToken);
}

[AutoProxy]
[RegisterService(typeof(IProductService), Lifetime = ServiceLifetime.Scoped)]
public class ProductService : IProductService
{
    [Retry(MaxRetries = 2, DelaySeconds = 1)]
    public virtual Task<ProductDto> GetAsync(long id, CancellationToken cancellationToken)
    {
        // 业务逻辑
        throw new NotImplementedException();
    }
}
```

行为特性可以写在接口方法或实现方法上。对应的类实现必须能被派生代理重写，通常声明为 `public virtual`，也可以使用未密封的 `override`。非虚方法、显式接口实现和仅有默认接口实现的方法带有行为标记时，编译会报错

继承的实现如果因同名重载而无法通过 `base` 调用，编译会报告 `AutoProxy007`。此时可在目标类型中明确重写该方法，或调整冲突的重载

通过 DI 获取代理后，通过接口或实现类型调用同一方法都会执行行为。多个接口方法映射到同一个实现时，它们的行为合并到同一个重写方法中。接口行为先于实现方法上的行为执行。同一方法上的行为按特性声明顺序执行，合并后使用相同 Options 类型的行为会产生编译错误

同步方法可以在实现签名上声明 C# 可空分析契约。例如，`[MaybeNullWhen(false)] out T value` 表示调用返回 `false` 时输出可能为空，通过具体代理类型调用也需要检查。成员初始化契约 `[MemberNotNull]` 和 `[MemberNotNullWhen]` 沿用基类声明

对于返回 `Task` 或 `ValueTask` 的方法，异步行为可能推迟或跳过原方法调用。如果调用方需要在拿到任务时就确定参数或成员非空，或要求某个条件下同步抛出异常，应在同步入口建立该契约。异步管道需要非空的任务对象，可空的异步结果应声明为 `Task<T?>` 或 `ValueTask<T?>`

例如，`Task SaveAsync([NotNull] string? name)` 承诺调用方拿到任务时 `name` 已经非空。为这个方法添加代理行为时，生成的重写方法无法满足基类的可空契约，按本仓库的编译配置会报 `CS8765`。需要入口校验时，可在同步入口检查 `name`，再调用接收 `string name` 的代理方法

目标类不能是 `static`、`sealed`、`abstract` 或 `record class`，并且至少包含一个 `public` 构造函数。不支持的目标或方法签名会产生 `AutoProxy001` 等编译错误，应按诊断调整声明，不要绕过代理手写重复逻辑

### Trace

在 `[AutoProxy]` 服务的可重写方法或对应接口方法上标注 `[Trace]`，通过 DI 获取服务后调用。默认节点名为 `实现类型名.方法名`，例如 `ProductService.GetAsync`。也可以指定固定名称，避免把用户或订单编号拼入节点名。

例如给上面的 `ProductService.GetAsync` 添加追踪，保留原方法体，只调整方法上的特性。

```csharp
[Trace(Name = "Product.Load")]
[Retry(MaxRetries = 2, DelaySeconds = 1)]
```

内置宿主启用 [OpenTelemetry](Observability.md#从本机开始) 后，`Tracing:Enabled` 和 `Tracing:BusinessMethod:Enabled` 默认开启。自定义宿主还需在[自动注册服务](#自动注册服务)时传入 `telemetry.TraceMethods`。修改配置后重启宿主。

| 特性顺序（从上到下） | 一个追踪节点覆盖的范围 |
|---|---|
| `[Trace]`、`[Retry]` | 首次调用到重试结束，包含重试等待 |
| `[Retry]`、`[Trace]` | 每次尝试各有一个节点 |
| `[Trace]`、`[ConcurrencyLimit]` | 包含等待并发许可的时间，参见 [SiteService.EditSiteAsync](../Application/Application.Service/Site/SiteService.cs) |
| `[Trace]`、`[Logging]` | 日志行为在业务节点内执行。模板默认过滤 `ProxyRuntime`，详见[日志导出](Observability.md#日志) |

接口上的行为先于实现方法执行。[ProductService 示例](#autoproxy-方法代理)中的 `[Logging]` 声明在接口上，因此仍在 `Product.Load` 外层。需要让某条业务日志关联到该节点时，可在方法内调用 `ILogger<T>`。

`[Trace]` 记录耗时和故障类型，单独标记取消，不读取参数、返回值或流元素。异步流从实际枚举开始追踪，每次枚举独立计时，结束、提前释放、异常或取消时关闭节点。

关闭业务追踪时，仅使用 `[Trace]` 的服务直接注册原实现。还声明了其他行为的服务使用保留这些行为的代理。开启追踪后，采样结果只影响链路记录，业务方法照常执行。

### Logging

`[Logging]` 记录 executing、executed 和 exception 阶段的结构化日志，包括方法、单次代理调用标识 `invocationId`、参数、耗时、结果和异常堆栈等信息。自定义行为可通过 `InvocationContext.InvocationId` 获取该 Guid。分布式链路的 `TraceId` 和 `SpanId` 由 `Activity.Current` 提供。

日志级别检查或写入失败时，业务调用仍会执行，调用方仍能取得业务返回值或收到原始业务异常

参数和结果日志会展开数组、`List<T>`、`Dictionary<TKey, TValue>` 等已知内存集合。延迟序列和无法确认可重复读取的集合保留为 `"<sequence-not-enumerated>"`，嵌套成员同样适用。

```csharp
[Logging]
public virtual Task SyncAsync(CancellationToken cancellationToken)
{
    // 业务逻辑
    return Task.CompletedTask;
}
```

### Cacheable

`[Cacheable]` 对有返回值的方法使用 `IDistributedCache` 缓存结果，缓存键包含方法和参数摘要：

```csharp
[Cacheable(TtlSeconds = 300)]
public virtual Task<ProductDto> GetAsync(long id, CancellationToken cancellationToken)
{
    // 查询逻辑
    throw new NotImplementedException();
}
```

- `TtlSeconds` 默认 `60`，必须大于 `0`
- `void` 和无结果的 `Task` 不写入缓存
- 缓存结果按照方法声明的返回类型序列化和反序列化，不自动保存实际运行时类型
- 当结果或其 DTO 成员含有延迟序列时，跳过本次缓存写入，由调用方枚举原结果。数组、`List<T>`、`Dictionary<TKey, TValue>` 和 `HashSet<T>` 等已知内存集合可正常缓存
- 声明为父类、接口或 `object` 时，派生类型特有数据可能无法在缓存命中后恢复；确需多态缓存时，应使用 `System.Text.Json` 的 `JsonPolymorphic`、`JsonDerivedType` 或自定义 `JsonConverter` 明确配置类型协议
- 普通缓存场景建议返回具体 DTO，生成器不尝试证明任意返回对象能否完整 JSON 往返
- 使用 `[Cacheable]` 的宿主必须注册 `IDistributedCache`，未注册时调用会抛出 `InvalidOperationException`
- 使用 `[Cacheable]` 的宿主必须注册 `IDistributedLock` 以提供缓存击穿保护，未注册时调用会抛出 `InvalidOperationException`
- 参数无法生成稳定摘要时跳过缓存
- 普通对象参数的摘要包含公开可读属性和公开实例字段，字段是否标记 `JsonInclude` 不影响其参与参数键生成

回源锁使用 60 秒租约并自动续期，获取锁后会再次读取缓存。缓存读取异常按未命中处理，获取回源锁失败（包括等待超时）时记录日志并执行业务方法，缓存写入失败则记录日志并保留业务结果，不会因此再次调用业务方法；调用取消仍向上传播。因此缓存防击穿不能代替业务幂等约束

### ConcurrencyLimit

`[ConcurrencyLimit]` 基于 `IDistributedLock` 限制方法并发：

```csharp
[ConcurrencyLimit(IsUseParameter = true, IsBlock = true, ExpirySeconds = 60, Semaphore = 1)]
public virtual Task ProcessAsync(long orderId, CancellationToken cancellationToken)
{
    // 业务逻辑
    return Task.CompletedTask;
}
```

| 参数 | 默认值 | 说明 |
|---|---:|---|
| `IsUseParameter` | `false` | 是否将参数摘要加入锁键 |
| `IsBlock` | `false` | `true` 时获取失败立即抛出“请勿频繁操作”，`false` 时等待 |
| `ExpirySeconds` | `0` | 小于等于 `0` 时使用 60 秒租约和等待时长 |
| `Semaphore` | `1` | 同一锁键允许的并发数，小于等于 `0` 时按 `1` 处理 |

运行期间会自动续期锁。使用该特性的宿主必须注册 `IDistributedLock`，否则调用时抛出 `InvalidOperationException`

`IsBlock = false` 的等待有租约时长对应的上限，超时抛出 `TimeoutException`；`IsBlock = true` 的阻断抛出 `InvalidOperationException`，不会自动转换为 `QueueLimitFilter` 的 400 响应。自动续期最终失败只记录日志，不会强制中止正在执行的方法，严格并发安全仍需业务数据约束保证

### Retry

`[Retry]` 在非取消异常发生后重试：

```csharp
[Retry(MaxRetries = 3, DelaySeconds = 2)]
public virtual Task SendAsync(CancellationToken cancellationToken)
{
    // 外部调用
    return Task.CompletedTask;
}
```

- `MaxRetries` 默认 `3`，表示首次失败后最多额外执行 3 次
- `DelaySeconds` 默认 `0`
- 两个参数都不能小于 `0`
- `OperationCanceledException` 不重试，取消令牌也会终止等待
- 重试日志写入失败时仍按配置重试。次数耗尽后原样抛出最后一次业务异常
- 是否幂等由业务方法负责保证

### 多行为顺序

多个行为按特性声明顺序包裹执行：

```csharp
[Logging]
[Retry(MaxRetries = 2)]
[Cacheable(TtlSeconds = 120)]
public virtual Task<ProductDto> GetAsync(long id)
{
    // 业务逻辑
    throw new NotImplementedException();
}
```

执行顺序为 `Logging → Retry → Cacheable → 实际方法`

生成代理会跨调用复用无状态的内置 Behavior 及其只读 Options，自定义 Behavior 和自定义 Options 仍按调用创建。Behavior 的单次调用状态应存放在 `InvocationContext.Features` 中，不要写入可跨调用复用的内置 Behavior 或 Options

同步行为按声明顺序执行 `OnBefore`，按逆序执行 `OnAfter`。发生异常时，仅逆序通知已进入且尚未结束的行为；异常回调自身失败会记录日志，不覆盖原始异常，也不阻止其余行为收到通知

自定义 Behavior 特性必须继承 `ProxyBehaviorAttribute<TBehavior>` 或 `ProxyBehaviorAttribute<TBehavior, TOptions>`，生成器直接通过泛型参数识别 Behavior 和 Options 类型。非泛型 `ProxyBehaviorAttribute` 仅作为统一标记基类，不用于动态指定 Behavior 类型

异步流方法会在实际枚举期间执行同步 Behavior 生命周期，并在枚举完成或调用方提前释放时向 `OnAfter()` 传递 `AsyncStreamResultSnapshot`。快照始终包含枚举数量、是否自然完成和是否存在未保留元素；默认不复制流元素。确实需要读取元素快照的自定义同步 Behavior 应同时实现 `IAsyncStreamResultCaptureBehavior`，启用后最多按枚举顺序保留前 100 项。捕获元素会转换为与原对象解耦且保留原始 JSON 类型的结构化快照，循环引用位置写入 `null`，其他序列化失败场景回退为字符串。`LoggingBehavior` 仅在 Information 日志启用且允许记录返回值时请求捕获

对于直接返回 `IAsyncEnumerable<T>` 的方法，代理在调用时执行一次原方法并保存源流。每次枚举都从同一个源流获取枚举器，并创建独立的调用上下文、自定义 Behavior 和自定义 Options。对于 `Task<IAsyncEnumerable<T>>` 和 `ValueTask<IAsyncEnumerable<T>>`，代理等待原方法返回源流，准备阶段的异常直接传播。三种形式都保留源流的可空契约。源流为 `null` 时，调用方直接或经 `await` 得到 `null`。源流非空时，行为生命周期从实际枚举时开始

枚举期间，Behavior 可通过 `ctx.CancellationToken` 响应方法参数或 `WithCancellation(token)` 传入的取消信号。两者都传入时，任意一方取消都会通知当前枚举的 Behavior

## 代理缓存与锁依赖

Cacheable 和 ConcurrencyLimit 代理统一解析宿主默认的 `IDistributedCache`、`IDistributedLock`，与业务服务直接注入及 HTTP 过滤器使用相同依赖。宿主集中注册一次，不需要程序集或类级的模块依赖声明

代理生成的缓存和锁 key 使用完整方法标识及相应参数摘要区分调用。手写缓存和锁操作时，由业务代码明确 key，例如 `Order:Submit:123`。多个业务数据库可以共用宿主的默认缓存与锁，数据库上下文选择不会改变这些依赖

## EF Core 软删除过滤器

生成器会查找 DbContext 直接声明的 `DbSet<T>`。实体继承 `Repository.Core.Bases.CD` 时，会为该实体生成：

```csharp
modelBuilder.Entity<TEntity>().HasQueryFilter(entity => entity.DeleteTime == null);
```

`DatabaseContext.OnModelCreating` 已统一调用：

```csharp
modelBuilder.ApplySoftDeleteFilters(this);
```

生成命名空间为当前程序集名加 `.Database.Generated`。各具体写上下文调用自己的生成映射，读上下文复用对应写模型。实体和公共基类可以来自引用程序集，发现范围仍由本上下文直接声明的 DbSet 决定

新增软删除实体时，继承 `CD` 并把实体加入对应 DbContext 的 `DbSet<T>` 即可，不要再重复写全局过滤器。确实需要查询已删除数据时使用 EF Core 的 `IgnoreQueryFilters()`

## EF Core JSON 列映射

对实体中的复杂对象或 `List<T>` 属性标记 `[JsonColumn]`：

```csharp
public class Product : CD
{
    [JsonColumn]
    public ProductSnapshot Snapshot { get; set; } = new();
}
```

生成器会为对应 DbContext 输出 `ComplexProperty` 或 `ComplexCollection` 的 JSON 映射。`DatabaseContext.OnModelCreating` 已统一调用：

```csharp
modelBuilder.ApplyJsonColumns(this);
```

当前根属性仅支持复杂类型或 `List<T>`，不支持把 `Dictionary<TKey, TValue>` 作为根属性，也不支持静态属性、索引器、无 getter 属性和循环嵌套。违反约束时会产生 `JsonColumn001` 至 `JsonColumn007` 编译诊断

JSON 属性按实际 `DbSet<T>` 实体解析，支持继承属性和泛型基类属性。派生类重写属性时可继承基类的 `JsonColumn` 声明，使用 `new` 隐藏属性时按派生类的新属性声明处理

## EF Core PostgreSQL 分区表

生成器会发现 DbSet 实体上的 `[PartitionTable]`，并为对应 DbContext 输出：

```csharp
modelBuilder.ApplyPartitionTables(this);
```

生成配置把分区策略、实际列名、周期数量和周期单位写入 EF Core Annotation，随后由 Repository.Core 中的模型校验、Migration SQL 生成器和运行维护服务共同使用

实体通过两个必填参数声明周期，例如 `[PartitionTable(1, PartitionUnit.Month)]`。周期单位支持 `Hour`、`Day`、`Month`、`Year`

完整用法、运行行为和使用边界见 [PostgreSQL 分区表](PostgreSqlPartitionTable.md)

## 新增能力时的检查清单

- 新服务是否可以直接使用 `[RegisterService]`
- 宿主是否只调用一次 `BatchRegisterServices`，使用 `[Trace]` 时是否传入 `telemetry.TraceMethods`
- 新后台服务是否已经由 `BatchRegisterBackgroundServices()` 覆盖
- 代理类是否同时标记 `[AutoProxy]` 和 `[RegisterService]`
- 被拦截方法是否可代理，并且调用方是否通过 DI 获取服务
- 缓存和并发行为所需的 `IDistributedCache`、`IDistributedLock` 是否已经注册
- 新的 `CD` 实体或 `[JsonColumn]` 属性是否已加入正确 DbContext
- 新分区实体是否满足主键和所有唯一约束包含雪花 ID 分区键
- 构建后是否检查了生成代码和编译诊断
