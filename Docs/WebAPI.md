# WebAPI 公共能力

**解决什么问题**　`Client.WebAPI` 和 `Admin.WebAPI` 共用一套 HTTP 请求处理流程，集中处理身份认证、跨域访问、异常响应和健康检查。新增接口时可以直接沿用这些能力，各宿主仍可分别配置允许的访问来源。

**场景示例**　管理后台换了域名，浏览器访问管理接口时提示跨域错误。先在 `Admin.WebAPI` 的 [CORS 配置](#cors)中核对 `Cors:AllowedOriginList`，填入管理页面的新来源，例如 `https://admin.example.com`。这项配置适用于该宿主下的接口。

只想为某个 Controller 或 Action 增加缓存、限流等行为时，参见 [WebAPI 过滤器](WebAPIFilters.md)。

## 公共启动链路

两个 WebAPI 通过 `WebAPI.Core.Extensions` 接入公共管道。下例展示主要调用顺序，省略了数据库、队列和其他基础设施注册。完整示例见 [Admin.WebAPI](../Presentation/Admin.WebAPI/Program.cs) 和 [Client.WebAPI](../Presentation/Client.WebAPI/Program.cs)。

```csharp
using NetEngine.Generated;
using WebAPI.Core.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.SetKestrelConfig();
var telemetry = builder.AddWebObservability();
builder.AddCommonServices();
builder.Services.BatchRegisterServices(traceBusinessMethods: telemetry.TraceMethods);

var app = builder.Build();

app.UseCommonMiddleware();
app.MapControllers();
app.MapHealthChecks("/healthz");
```

| 入口 | 主要职责 |
|---|---|
| `SetKestrelConfig()` | 读取 Kestrel 证书配置并设置 HTTPS 默认行为 |
| `AddWebObservability()` | 在队列和应用服务注册前读取各宿主 [OpenTelemetry 配置](Observability.md)，按需接入 HTTP 采集和业务追踪 |
| `AddCommonServices()` | 注册 MVC、CORS、JWT、授权、JSON、Swagger 和健康检查 |
| `BatchRegisterServices(traceBusinessMethods: telemetry.TraceMethods)` | 由[源码生成器](SourceGenerator.md#自动注册服务)注册应用服务，并按启动配置选择是否启用 `[Trace]` |
| `UseCommonMiddleware()` | 接入转发头、请求体重复读取、Swagger、异常处理、CORS、HTTPS、认证和授权 |
| `MapHealthChecks("/healthz")` | 暴露当前 WebAPI 宿主的健康检查端点 |

中间件顺序已经集中在 `UseCommonMiddleware()` 中维护，宿主应调用这个入口，不要在不同 WebAPI 项目中复制一套顺序不同的公共中间件

## 应用服务调用

Controller、权限适配服务和请求处理器通过 `Application.Interface` 调用应用服务，参数和返回模型放在 `Application.Model`。Controller 保留路由、鉴权、参数适配与结果包装，应用实现负责业务判断、编排及事务

```csharp
using Application.Interface.User;
using Application.Model.User.User;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebAPI.Core.Extensions;

[ApiController]
[Route("[controller]/[action]")]
[Authorize]
public class UserController(IUserService userService) : ControllerBase
{
    [HttpGet]
    public Task<UserDto?> GetUser() => userService.GetUserAsync(User.GetUserId());
}
```

构造函数注入和 `[FromServices]` 参数均使用应用接口。宿主继续引用实现类库并调用 `BatchRegisterServices` 完成接口注册。HTTP 公共能力和健康检查按各自的宿主职责组织。完整依赖边界见 [架构与项目边界](Architecture.md#application)

## 支付接入

Client.WebAPI 引用 `Application.Service.Payment`，通过 `IPayService` 提供微信 JSAPI、App、H5、Native，以及支付宝小程序、PC、H5 支付。仅使用支付的宿主需要引用此项目，服务由 `BatchRegisterServices` 注册

支付配置存放在业务库的 `AppSetting` 中，同一套配置的记录使用相同 `Module`、`GroupId`：

| Module | 必需的配置键 |
|---|---|
| `WeiXinPay` | `AppId`、`MchId`、`MchApiCertId`、`MchApiCertKey`、`MchApiV3Key` |
| `AliPayMiniApp`、`AliPayWeb` | `AppId`、`AppPrivateKey`、`AliPayPublicKey` |

每个支付模块使用一个配置组。微信通知按商户号查找配置组，支付宝通知按应用 ID 查找配置组。组内必需键须齐全且唯一

微信接入使用平台证书模式，自动下载并缓存平台证书，通过通知头中的序列号选择证书验签。服务器时间须保持同步，以校验签名时间戳。同一商户的平台证书下载间隔至少为 60 秒，下载失败也计入限制；已有匹配证书的正常验签不受该间隔影响

协议细节可参考[微信支付通知](https://pay.wechatpay.cn/doc/v3/merchant/4012791902)及[支付宝异步通知](https://developer.alibaba.com/docs/doc.htm?articleId=106448&docType=1&treeId=193)

支付平台通知路径为 `/Pay/WeiXinPayNotify/{mchid}` 和 `/Pay/AliPayNotify`。如果宿主通过 `Request.PathBase` 提供应用前缀，生成的通知地址会包含该前缀，例如 `/api/Pay/AliPayNotify`

## 配置文件

公共配置位于各宿主的 `appsettings.json` 与 `appsettings.Development.json`

| 配置节 | 用途 |
|---|---|
| `ConnectionStrings:dbConnection` | 当前业务主数据库连接字符串 |
| `ConnectionStrings:dbReadConnection` | 当前业务只读连接字符串；为空时回退到业务主库；宿主构建读取连接时会自动追加 `Options=-c default_transaction_read_only=on` |
| `ConnectionStrings:redisConnection` | 宿主默认分布式缓存和 Redis 锁连接字符串 |
| 组件连接及 `DatabaseIdentity` | 日志写读库、事件目标、共享 ID Redis 和维护锁配置，完整键名及默认目标见 [业务模块接入](DatabaseModules.md#redis-与共享资源) |
| `DatabaseLogger` | 数据库日志的 Project、保留天数与缓冲设置，见 [数据库日志](DatabaseLogger.md) |
| `EventBus` | 进程广播后端、项目环境范围和历史保留时间，详见 [进程广播事件](EventBus.md) |
| `Cors:AllowedOriginList` | 允许跨域访问的来源列表 |
| `JWT` | Token 签发和验证配置 |
| `RSA` | `RSADecryptFilter` 使用的字段解密密钥 |
| `TencentCloudFileStorage` | 腾讯云文件存储配置 |
| `AliCloudFileStorage` | 阿里云文件存储配置 |
| `FileServerUrl` | 文件访问地址 |

开发环境会加载 `appsettings.Development.json` 并覆盖同名配置。新增配置前，应同时确认两个 WebAPI 宿主是否都需要该配置

读写上下文的选择、只读账号要求、保存后立即刷新和多读库配置见 [数据库读写分离](DatabaseReadWriteSeparation.md)

LLM 模型与应用配置保存在数据库中，不使用宿主配置文件中的 `LLM:Providers` 配置节，详细说明见 [LLM 调用](LLM.md)

## CORS

CORS 白名单读取自：

```json
{
  "Cors": {
    "AllowedOriginList": [
      "*.xxx.com",
      "localhost",
      "localhost:6000",
      "https://admin.xxx.com",
      "https://localhost:5173"
    ]
  }
}
```

支持的匹配方式：

| 写法 | 匹配行为 |
|---|---|
| `*` | 允许全部来源 |
| `*.xxx.com` | 匹配该域名的子域名，不限制协议和端口 |
| `xxx.com` | 匹配指定主机，不限制协议和端口 |
| `localhost` | 匹配本地主机，不限制端口 |
| `localhost:6000` | 同时匹配主机和端口 |
| `https://xxx.com` | 同时匹配协议和主机 |
| `https://localhost:6000` | 同时匹配协议、主机和端口 |

匹配时会忽略主机名大小写。`*.xxx.com` 只匹配带子域名的主机，不匹配根域名 `xxx.com`；如果两者都需要，应分别配置

当前策略允许任意请求头、任意 HTTP 方法和凭据，并将预检结果缓存两小时。开发环境可以在 `appsettings.Development.json` 中单独配置 `localhost` 或指定端口

上面的列表展示不同匹配写法，实际配置只保留需要的来源。加入 `*` 会允许所有可解析的来源，使其他白名单条目失去限制作用；仅需要白名单时不要加入该条目

## JWT 认证与权限校验

`JWT` 配置模型包含：

| 字段 | 用途 |
|---|---|
| `Issuer` | Token 签发者 |
| `Audience` | Token 使用方 |
| `PrivateKey` | 签发 Token 使用的 ECDSA 私钥 |
| `PublicKey` | 验证 Token 使用的 ECDSA 公钥 |
| `Expiry` | Token 有效期 |

公共服务使用 Bearer JWT 作为默认认证方案，并通过 `PublicKey`、`Issuer` 和 `Audience` 验证 Token

Controller 或 Action 使用 `[Authorize]` 后，除了要求用户已经通过认证，还会调用当前宿主的 `IPermissionService` 校验接口权限。明确允许匿名访问的接口使用 `[AllowAnonymous]`

管理端和客户端 API 分别提供自己的 `PermissionService` 实现。权限校验期间如果生成了新 Token，会通过响应头 `NewToken` 返回，并通过 `Access-Control-Expose-Headers` 允许浏览器读取

开启 [HTTP 请求追踪](Observability.md#用一个-traceid-查看跨进程调用) 后，已采样请求还会返回 `TraceId` 响应头。允许跨域的前端可以读取它，不需要将观测平台的凭据交给浏览器

Swagger 会为需要授权且没有 `[AllowAnonymous]` 的接口添加 Bearer Token 输入支持

### 用户身份边界

Controller 直接通过 ASP.NET Core 提供的 `ControllerBase.User` 获取当前请求用户，并使用 WebAPI.Core 的 `ClaimsPrincipalExtension.GetUserId()` 解析用户 ID。PermissionService 从 `AuthorizationHandlerContext.User` 读取相同的可信身份和 Token 续签 Claims

Controller 将解析结果以 `actorUserId` 或 `targetUserId` 明确传给 Application Service，客户端 DTO 不承载当前操作人的用户 ID。允许匿名的调用使用 `GetUserIdOrNull()`，未认证时传入 `null`

Application Service 不读取 HTTP 请求上下文。需要后台任务代表用户继续执行时，由入队端把可信 `actorUserId` 写入任务参数

## RSA 字段解密

使用 `RSADecryptFilter` 时，宿主需要提供：

```json
{
  "RSA": {
    "PublicKey": "",
    "PrivateKey": ""
  }
}
```

过滤器通过 `PrivateKey` 解密标记了 `[RSAEncrypted]` 的请求字段。具体标记方式、支持的参数形态和执行行为见 [WebAPI 过滤器](WebAPIFilters.md#rsadecryptfilter)

## Swagger 与异常处理

- Development 环境启用 Swagger 和 Swagger UI，默认入口为 `/swagger`
- Swagger 按泛型类型和实际类型参数分别命名组件，例如用户分页和角色分页各自对应独立的响应模型
- 非 Development 环境启用响应压缩和统一异常处理中间件。未处理的内部故障返回 HTTP 500 和通用 `errMsg`，`BadHttpRequestException` 保留请求错误状态码
- 保存时直接抛出 EF Core 的 `DbUpdateConcurrencyException` 并进入统一异常处理中间件时，接口返回 HTTP 400 和提示“数据已发生变化，请刷新后重试”
- MVC 始终注册全局 `ExceptionFilter`，用于处理进入 MVC 过滤器管线后的异常
- 请求模型中的普通枚举须使用已声明的值。`[Flags]` 枚举还可组合已声明的标志位，若要接受零值，需显式声明零值成员
- 请求模型验证失败时，返回包含 `errMsg` 的 `400 Bad Request`

WebAPI 启动后，Debug 构建会在控制台输出 Swagger 地址

## 健康检查

`Client.WebAPI` 与 `Admin.WebAPI` 都将健康检查映射到：

```text
/healthz
```

当前检查项包括：

- `CacheHealthCheck`：通过 `IDistributedCache` 验证缓存写入
- 宿主显式注册 `DatabaseHealthCheck<TContext>`，分别命名为 `Business.Write`、`Business.Read`、`Log.Write`，管理端另含 `Log.Read`，事件后端均以 `EventBus` 命名：Database 模式检查其数据库连接，Redis 模式通过 `RedisEventHealthCheck` 检查实际事件 Redis 连接
- 数据库检查只验证目标连接可访问性，不依赖 User 等业务表；WebAPI.Core 只注册检查管线和发布器，不默认加载业务上下文

这些检查不验证全部表结构、主库写权限、复制延迟或分区是否齐全，不能代替对应业务接口的验证

健康检查后台发布器启动后延迟 10 秒执行，之后每 60 秒运行一次。`TaskService` 是 Worker Service 宿主，不提供 `/healthz` HTTP 路由

## 新增或调整 WebAPI 宿主检查清单

- 调用 `SetKestrelConfig()`、`AddCommonServices()` 与 `UseCommonMiddleware()`
- 按宿主实际用途注册数据库、缓存、资源健康检查和 `IPermissionService`；只使用 HTTP 公共能力不要求业务数据库
- 调用 `BatchRegisterServices` 与 `BatchRegisterBackgroundServices()` 保持生成式注册链路
- 应用服务接口放入 `Application.Interface`，同步实现、接口注册和全部消费方注入
- 映射 Controller 和 `/healthz`
- 同时检查 `appsettings.json` 与 `appsettings.Development.json`
- 为需要权限的 Controller 或 Action 添加 `[Authorize]`
- 只有明确公开的接口才添加 `[AllowAnonymous]`
- 使用公共过滤器前阅读 [WebAPI 过滤器](WebAPIFilters.md) 并确认依赖已经注册
