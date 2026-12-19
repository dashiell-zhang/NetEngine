# NetEngine 使用文档

**解决什么问题**　一个功能可能同时涉及接口、业务服务、数据库和后台任务。这里按开发目标列出对应文档，方便你从手头的问题找到需要修改的组件和接入步骤。首次运行项目可先看[快速开始](../README.md#快速开始)。

**场景示例**　要实现“订单提交成功后发通知”，先看[如何让订单和通知任务一起提交](ArchitectureDiagrams.md#42-事务入队)，再看[如何编写队列消费者](TaskService.md#声明消费者)。如果还需要所有在线实例刷新缓存，继续看[事件广播](EventBus.md)。

## 文档导航

| 文档 | 适合在什么时候阅读 | 主要内容 |
|---|---|---|
| [框架架构设计图](ArchitectureDiagrams.md) | 希望整体理解框架与数据流时 | 分层、应用接口调用、注册、存储、任务、日志事件与部署图 |
| [架构与项目边界](Architecture.md) | 新增功能、调整分层或拆分项目时 | 分层职责、应用契约、依赖方向、宿主引用与项目拆分原则 |
| [WebAPI 公共能力](WebAPI.md) | 调整 API 宿主、公共配置或中间件时 | 启动链路、配置、CORS、认证、Swagger 和健康检查 |
| [部署配置生成器](Deployment.md) | 需要生成 Nginx、systemd 或云效流水线配置时 | 配置项、生成命令、产物和首次部署准备 |
| [分布式锁](DistributedLock.md) | 需要防止重复执行或限制跨实例并发时 | Redis 锁、内存锁、等待与立即返回、租约续期 |
| [源码生成器](SourceGenerator.md) | 新增服务、后台服务、代理行为或 EF Core 映射时 | 自动 DI、AutoProxy、软删除过滤器、JSON 列映射和分区声明 |
| [业务模块与数据库接入](DatabaseModules.md) | 组合多个业务库或拆分服务时 | 模型归属、上下文固定绑定、本地契约及共享资源 |
| [数据库工具](RepositoryTool.md) | 生成迁移或索引差异时 | 连接配置、EF Core 迁移、交互式 JSON 索引检查 |
| [ID 生成器](IdentifierGenerator.md) | 接入日志、事件、队列及多实例发号时 | 共享 Redis、节点占用、租约有效性与故障处理 |
| [数据库读写分离](DatabaseReadWriteSeparation.md) | 迁移查询、配置读库或规划多个读副本时 | 读写上下文、连接配置、一致性边界和健康检查 |
| [NetEngine 轻量接收端](ObservabilityServer.md) | 使用默认方案，在现有管理后台排查问题时 | [接入清单](ObservabilityServer.md#接入清单)、分区与保留期、[性能监控](ObservabilityServer.md#管理端性能监控)、[链路追踪](ObservabilityServer.md#管理端链路追踪)、[日志查询](ObservabilityServer.md#管理端日志查询) |
| [OpenTelemetry](Observability.md) | 选择采集信号和上报目标时 | 宿主开关、采样与脱敏、业务方法和异步传播、[接收端选择](Observability.md#数据去向) |
| [SigNoz Community](SigNoz.md) | 评估更大采集负载、自定义仪表盘或告警时 | Docker Compose 本机联调、[切换与回退](SigNoz.md#接入宿主)、验证和许可核对 |
| [数据库日志](DatabaseLogger.md) | 调整日志吞吐、内存预算或排查日志积压时 | 非阻塞入队、重要日志预留缓冲、文件恢复、入库与监控指标 |
| [本地文件日志](LocalFileLogger.md) | 调整文件日志吞吐或排查写入与清理故障时 | 非阻塞入队、追加失败回退、尾部恢复、清理范围与监控指标 |
| [PostgreSQL 分区表](PostgreSqlPartitionTable.md) | 为新实体声明雪花 ID 分区或维护后续子分区时 | 实体注解、UTC+8 周期单位、Migration SQL 和 Repository.Core 显式维护 |
| [TaskService](TaskService.md) | 新增定时任务或队列任务时 | 任务声明、入队、启用、调度、回调、子任务和重试 |
| [进程广播事件](EventBus.md) | 需要所有存活实例处理通知并支持短暂断线补收时 | 特性监听、Redis Streams、EF 后端与一小时历史 |
| [WebAPI 过滤器](WebAPIFilters.md) | 为 Controller 或 Action 增加通用 HTTP 行为时 | 异常、缓存、ETag、并发限制、RSA 解密和签名校验 |
| [LLM 调用](LLM.md) | 生成文本、接入 Jev 或扩展 LLM 协议时 | 模型与应用配置、聊天和流式调用、System One 决策模板与 C# 示例 |

## 建议阅读顺序

新人第一次接触仓库时，建议先阅读根目录 [README](../README.md) 完成本地启动，再阅读 [架构与项目边界](Architecture.md) 和 [源码生成器](SourceGenerator.md)，了解代码放置位置与自动注册方式

按任务类型继续阅读：

- 修改并发控制、缓存防击穿或任务执行锁：阅读 [分布式锁](DistributedLock.md)
- 调整 API 宿主、公共配置、CORS 或认证：阅读 [WebAPI 公共能力](WebAPI.md)
- 迁移数据库查询或配置只读副本：阅读 [数据库读写分离](DatabaseReadWriteSeparation.md)
- 首次启用可观测性：按[接入清单](ObservabilityServer.md#接入清单)准备独立观测库和管理端权限，再[开启业务宿主采集](Observability.md#从本机开始)
- 为新表启用雪花 ID 分区：阅读 [PostgreSQL 分区表](PostgreSqlPartitionTable.md)
- 新增任务宿主能力：阅读 [TaskService](TaskService.md)
- 新增跨进程广播监听或切换事件后端：阅读 [进程广播事件](EventBus.md)
- 新增或调整 Controller 过滤器：阅读 [WebAPI 过滤器](WebAPIFilters.md)
- 调用模型或扩展 LLM Provider：阅读 [LLM 调用](LLM.md)
- 修改部署参数或模板：阅读 [部署配置生成器](Deployment.md)

## 阅读与示例约定

- 文档中的仓库路径以解决方案根目录为基准，命令默认也从根目录执行，另有说明的除外
- 代码块通常展示接入片段，可能省略 `using`、依赖注入和业务类型定义；示例中的 Service、DTO 和实体名不代表仓库一定存在同名实现
- 应用服务供 WebAPI 或任务调用时，在 `Application.Interface` 定义契约并通过接口注入；数据库、锁、事件等专题中的实现片段放在相应应用服务内部，宿主启动注册与基础设施组件沿用各自入口
- Debug / Release 是编译配置，Development / Production 是宿主运行环境，两者分别决定条件编译代码和运行时环境分支，不能相互替代
- 迁移、部署与数据库 SQL 命令按对应步骤和目标环境执行，阅读或修改文档本身不要求执行这些命令

Agent 的修改范围、代码风格、授权边界与验证要求统一维护在根目录 [AGENTS.md](../AGENTS.md)，本目录专注于能力用法。核对行为时，继续检查专题文档指向的实际代码
