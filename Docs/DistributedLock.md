# 分布式锁

**解决什么问题**　同一项业务可能同时被多个请求或后台任务处理。用 `IDistributedLock` 为同一资源指定相同的锁键，可以让操作依次执行，也可以限制同时执行的数量。跨进程协调使用 Redis，单进程内可使用内存锁。

**场景示例**　两台服务器同时收到同一笔订单的处理请求，都用 `order:1001` 作为锁键。先拿到锁的请求处理订单，提交事务后释放锁。另一个请求拿到锁后重新读取订单状态，发现已经处理过，就跳过本次操作。

## 如何选择

| 实现 | 注册方式 | 适用场景 |
|---|---|---|
| Redis 锁 | `AddRedisLock(...)` | WebAPI、TaskService、多进程或多机器部署 |
| 内存锁 | `AddInMemoryLock()` | 单进程客户端或明确不需要跨进程互斥的场景 |

内存锁只在当前进程内生效，不能阻止另一进程或另一台机器执行相同操作。服务端部署默认应使用 Redis 锁

相关项目：

- `Infrastructure/DistributedLock`：抽象和锁句柄
- `Infrastructure/DistributedLock.Redis`：Redis 实现
- `Infrastructure/DistributedLock.InMemory`：进程内实现

## 注册

服务端宿主使用 Redis：

```csharp
services.AddRedisLock(options =>
{
    options.Configuration = builder.Configuration.GetConnectionString("redisConnection")!;
    options.InstanceName = "lock";
});
```

`Configuration` 使用 StackExchange.Redis 连接字符串，`InstanceName` 是 Redis 物理键的统一前缀

仅需进程内互斥时：

```csharp
services.AddInMemoryLock();
```

一个宿主注册一套默认业务锁和一套默认分布式缓存。缓存使用标准注册入口：

```csharp
services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = builder.Configuration.GetConnectionString("redisConnection")!;
    options.InstanceName = "cache";
});
```

应用服务直接注入 `IDistributedLock` 和 `IDistributedCache`，自动代理与 HTTP 过滤器使用同一套默认服务。不同业务通过具体 key 区分，例如 `Order:Submit:123`、`User:Profile:456`；需要协调同一资源的操作应使用相同 key。接入第二个业务数据库不需要再次注册业务缓存或锁

不同宿主可通过 Redis 地址、库编号和前缀隔离业务缓存及锁；需要共享缓存或竞争同一把锁的宿主使用一致配置。默认锁重复注册会报错，默认缓存由宿主集中配置一次

共享日志分区维护使用专用命名锁，通过 `AddRedisLock(serviceKey, options => ...)` 注册确定的协调目标，避免业务 Redis 隔离后共享资源失去协调。业务服务无需声明或选择这些标识。完整配置关系见 [业务模块](DatabaseModules.md)

## 等待获取锁

`LockAsync` 会等待锁可用，超过等待时长后抛出 `TimeoutException`：

```csharp
public class OrderService(IDistributedLock distributedLock)
{
    public async Task ProcessAsync(long orderId, CancellationToken cancellationToken)
    {
        await using (await distributedLock.LockAsync(
            $"order:{orderId}",
            TimeSpan.FromSeconds(30),
            cancellationToken: cancellationToken))
        {
            // 需要互斥执行的业务逻辑
        }
    }
}
```

`expiry` 同时表示单次租约时长和锁竞争的等待预算。未传或传入 `default` 时使用 1 分钟；Redis 连接建立和命令执行仍受客户端自身超时影响，该值不是整个调用的硬性截止时间。需要总时限时应传入带超时的取消令牌

## 尝试获取锁

`TryLockAsync` 只尝试一次，锁被占用时返回 `null`：

```csharp
await using var lockHandle = await distributedLock.TryLockAsync(
    $"order:{orderId}",
    TimeSpan.FromSeconds(30),
    cancellationToken: cancellationToken);

if (lockHandle is null)
{
    return;
}

// 成功持有锁后的业务逻辑
```

适合“已有实例执行时直接跳过或返回提示”的场景

## 并发信号量

`semaphore` 表示同一个逻辑键允许同时持有锁的数量，默认值为 `1`：

```csharp
await using var lockHandle = await distributedLock.TryLockAsync(
    "image:convert",
    TimeSpan.FromMinutes(2),
    semaphore: 4,
    cancellationToken: cancellationToken);
```

同一逻辑键的调用方应使用相同的 `semaphore`。Redis 锁和进程内锁都按每次申请传入的上限判断是否还有名额。调低上限后，已有租约可以续期。使用新上限的申请要等持有者总数低于该上限才能成功

## 长任务续期

如果业务执行时间可能超过初始租约，需要在租约到期前调用 `RenewAsync`：

```csharp
var renewed = await distributedLock.RenewAsync(
    lockHandle,
    TimeSpan.FromMinutes(2),
    cancellationToken);
```

只有租约仍然有效时才能续期。租约到期、句柄已释放或句柄类型与当前锁实现不匹配时，`RenewAsync` 返回 `false`。进程内锁归还名额时会唤醒等待同一键的调用重新竞争，原有的等待期限和取消令牌仍然生效。长任务通常需要后台循环续期，并在业务结束时停止续期循环

`ConcurrencyLimit`、`Cacheable` 代理行为和 TaskService 队列执行器已经包含自动续期逻辑，使用这些能力时不需要再手写续期。HTTP 层的 `QueueLimitFilter` 和 `CacheDataFilter` 不会自动续期，不能混用这两组能力的租约预期

锁到期或续期失败不会自动终止已经开始的业务操作。代理行为会记录租约丢失，业务仍可能继续执行；关键写入还需要幂等、唯一约束或事务保证，不能把持有过锁视为始终独占执行的证明

## 参数和释放规则

- `key` 不能为空或空白
- `expiry` 必须大于零；`default` 会转换为 1 分钟
- `semaphore` 必须大于零
- 等待和续期都支持 `CancellationToken`
- 锁句柄实现了 `IDisposable` 和 `IAsyncDisposable`，异步代码优先使用 `await using`
- Redis 句柄的 `Dispose()` 只发起异步释放，`DisposeAsync()` 才等待释放流程完成；需要等待解锁时使用后者
- 不要缓存或复用已经释放的锁句柄
- 释放失败会记录日志，但不应覆盖已经得到的业务结果

业务代码应使用稳定、可读且带业务命名空间的逻辑键，例如 `order:123` 或 `user:sync:456`

多个操作需要保护同一资源时，使用同一个 `IDistributedLock` 锁键。取得锁后再用 EF Core 查询当前状态并执行写入，涉及事务时持锁至提交或回滚

## 与 AutoProxy 的关系

方法级并发控制可以使用 `[ConcurrencyLimit]`，底层同样依赖 `IDistributedLock`：

```csharp
[ConcurrencyLimit(IsUseParameter = true, IsBlock = true, ExpirySeconds = 60)]
public virtual Task ProcessAsync(long orderId, CancellationToken cancellationToken)
{
    // 业务逻辑
    return Task.CompletedTask;
}
```

简单的方法级限制优先使用该特性；需要多个操作共享同一锁、动态控制键或自行处理未获取锁结果时，直接注入 `IDistributedLock`

AutoProxy 的完整用法见 [源码生成器](SourceGenerator.md#autoproxy-方法代理)
