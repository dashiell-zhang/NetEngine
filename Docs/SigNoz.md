# SigNoz Community 本地部署

**什么时候考虑 SigNoz**　NetEngine 默认使用[轻量 OTLP 接收端](ObservabilityServer.md)。如果线上采集量增长，写入和长时间范围查询持续争用数据库资源，或团队需要自定义仪表盘、告警和更灵活的检索，可以评估 SigNoz。应用继续使用 OpenTelemetry，无需改写业务埋点。

仓库的 [Docker Compose 配置](../Deployment/Observability/compose.yaml) 用于**本机联调与选型验证**，包含 Collector、ClickHouse 和 SigNoz Community。生产部署前应按峰值写入量、标签数量、查询并发和保留期验证容量，另行规划高可用、备份与访问控制。本机配置不代表生产吞吐能力。

面板和两个接收端口只绑定本机 IPv4 回环地址，Collector 未配置 TLS 或身份认证。请勿直接将这些端口开放到公网。已有 SigNoz 部署时可直接[接入宿主](#接入宿主)。

## 启动

准备支持 Linux 容器的 Docker 和 Compose v2 或更高版本。初始化脚本支持 `amd64` 和 `arm64`。建议为 Docker 分配至少 8 GB 内存并预留磁盘空间。首次启动需要访问 Docker Hub 和 GitHub Releases。

部署前请先[核对组件许可](#使用范围与许可核对)，尤其是 Collector 的 AGPL-3.0 许可。以下命令从仓库根目录执行。

```powershell
Set-Location Deployment/Observability
docker compose config --quiet
docker compose pull
docker compose up -d
docker compose ps -a
```

默认项目名为 `netengine-otel-signoz`。后续命令在 `Deployment/Observability` 目录执行。如需并行运行多套环境，为每套环境指定不同的项目名和宿主端口，后续命令沿用对应的 `docker compose -p <项目名>`。

首次初始化可能需要数分钟。用 `docker compose ps -a` 对照以下状态。

| 服务 | 正常状态 | 用途 |
|---|---|---|
| `histogram`、`schema` | `Exited (0)` | 前者下载并校验[直方图分位数函数](https://github.com/SigNoz/signoz/releases/tag/histogram-quantile%2Fv0.0.1)，后者初始化 ClickHouse 的观测表。均不修改业务库 |
| `keeper`、`clickhouse`、`signoz` | 运行中，健康检查通过 | 协调存储、保存观测数据和提供面板 |
| `collector` | 运行中 | 监听两个 OTLP 端口并写入 ClickHouse |

打开[本地面板](http://127.0.0.1:18080/)，首次使用时创建独立的本地管理员账号。账号、仪表盘和告警配置保存在 SigNoz 的 SQLite 卷中，观测数据保存在 ClickHouse 卷中。

## 接入宿主

| 用途 | 宿主机默认地址 | 可覆盖的 Compose 环境变量 |
|---|---|---|
| 面板 | `http://127.0.0.1:18080` | `SIGNOZ_UI_PORT` |
| OTLP gRPC | `http://127.0.0.1:14317` | `SIGNOZ_GRPC_PORT` |
| OTLP HTTP/Protobuf | `http://127.0.0.1:14318` | `SIGNOZ_HTTP_PORT` |

从 NetEngine 接收端切换时，保留原有服务名、采样策略和日志级别。先用一个测试宿主验证，再同步切换同一条链路涉及的其他宿主。每个宿主只向一个目标导出，混用目标会把同一条链路的节点分散到两个平台。

**先移除原接收端的 `X-Api-Key`**。检查环境变量、应用配置和部署密钥，避免把旧密钥发往新平台。下面的 PowerShell 示例适用于直接在本机运行的宿主，保留默认 `HttpProtobuf`，使用本机 Compose 的 HTTP 端口：

```powershell
Remove-Item -LiteralPath 'Env:OpenTelemetry__Otlp__Headers__X-Api-Key' -ErrorAction SilentlyContinue
$env:OpenTelemetry__Enabled = 'true'
$env:OpenTelemetry__Otlp__Protocol = 'HttpProtobuf'
$env:OpenTelemetry__Otlp__Endpoint = 'http://127.0.0.1:14318'
```

若使用 gRPC，将最后两项分别改为 `Grpc` 和 `http://127.0.0.1:14317`。地址只填基础地址，不附加信号路径。接入线上 Collector 时使用实际 HTTPS 地址和该平台要求的凭据，不使用上表的本机地址。修改后重启采集宿主并[确认数据](#确认数据)。

若应用容器与 Collector 在同一个 Compose 默认网络内，使用 `http://collector:4317`（gRPC）或 `http://collector:4318`（HTTP/Protobuf）。容器内的 `127.0.0.1` 指向容器自身。需要跨进程查看任务和广播时，继续[开启上下文传播](Observability.md#接通队列与广播)。

**历史数据与回退**　切换后在 SigNoz 查看新数据，`Admin.App` 的三个观测页面仍只读取 PostgreSQL 中的记录。切换不迁移历史数据，也不改变原库的保留策略。需要回退时，确认原接收端健康，移除 SigNoz 专用凭据，恢复原地址、`HttpProtobuf` 和对应的 `X-Api-Key`，重启各采集宿主并用新请求验证。

## 确认数据

重启已配置的宿主，访问一个普通业务路由，或让 TaskService 执行一次已启用的任务。面板中选择覆盖操作时刻的时间范围，按实际开启的信号核对。

| 页面 | 如何确认 |
|---|---|
| Traces | 按 `service.name` 查找请求或任务，展开具体节点查看耗时与上下游调用 |
| Logs | 选取执行时写过日志的节点。在 Logs Explorer 中按 `trace_id = '<实际 TraceId>'` 查整条链路，再加 `AND span_id = '<实际 SpanId>'` 限定到该节点。日志需通过[类别和级别过滤](Observability.md#日志) |
| Metrics | 查找 `dotnet.process.cpu.time` 等运行时指标，等待至少一个宿主导出周期。任务指标可搜索 `netengine.task` |
| Services | [Collector](../Deployment/Observability/collector.yaml) 从收到的服务端 Span 计算请求速率、错误率和延迟，每 15 秒导出一次。只开启 Metrics 时，优先在 Metrics 页面核对数据 |

按环境筛选时，Collector 保留 `deployment.environment.name`，并在 `deployment.environment` 缺失时复制该值。

## 停止、恢复及排障

| 目的 | 在部署目录执行 |
|---|---|
| 查看启动与导出日志 | `docker compose logs --tail 50 schema collector signoz` |
| 暂停或恢复采集 | `docker compose stop collector` 或 `docker compose start collector` |
| 停止或恢复整套环境 | `docker compose stop` 或 `docker compose up -d` |
| 移除本项目容器和网络，保留命名卷 | `docker compose down` |

`docker compose down -v` 会同时删除命名卷中的观测数据、账号与面板配置。恢复采集后用新请求验证，停机期间的数据可能已丢失。

| 现象 | 检查项 |
|---|---|
| 端口冲突 | 在当前终端设置端口环境变量，例如 `$env:SIGNOZ_GRPC_PORT='24317'`。重新执行 `docker compose up -d` 并同步宿主地址 |
| 初始化失败 | 先查看 `docker compose logs histogram keeper clickhouse schema`。核对 GitHub 下载、哈希、可用内存、磁盘与 Docker 文件挂载权限，排除故障后重新启动 |
| 面板正常却没有数据 | 区分面板地址和 OTLP 地址，检查协议、服务名、采样率、日志级别、时间范围、宿主和容器时钟以及 Collector 日志 |
| 能看到日志却找不到链路 | 确认输出时存在 Activity，Trace 信号已开启且被采样，日志和链路仍在保留期内 |
| 确认服务与版本 | 检查 [SigNoz 健康端点](http://127.0.0.1:18080/api/v1/health)，用 `docker compose images` 核对实际运行的镜像 |

## 使用范围与许可核对

NetEngine 通过 OTLP 连接独立部署的服务。各组件有各自的许可，以下链接对应 [Compose 文件](../Deployment/Observability/compose.yaml) 固定的版本。升级镜像、修改组件或对外交付时，请按实际使用方式重新核对。

| 组件 | 版本 | 许可文件 |
|---|---|---|
| `signoz/signoz-community` | `v0.154.0` | [MIT Expat 及适用范围](https://github.com/SigNoz/signoz/blob/v0.154.0/LICENSE)，企业目录和第三方组件分别适用各自许可 |
| `signoz/signoz-otel-collector` | `v0.166.0` | [AGPL-3.0](https://github.com/SigNoz/signoz-otel-collector/blob/v0.166.0/LICENSE)，`collector` 和 `schema` 均使用该镜像 |
| ClickHouse Server 与 Keeper | `25.12.5` | [Apache-2.0](https://github.com/ClickHouse/ClickHouse/blob/v25.12.5.44-stable/LICENSE) |
| `histogram-quantile` | `v0.0.1` | [MIT Expat 及第三方声明](https://github.com/SigNoz/signoz/blob/histogram-quantile/v0.0.1/LICENSE) |

如果单位限制使用 AGPL 组件，请在部署前完成审查或选择其他 OTLP 接收端。生产环境还需要单独规划访问控制、TLS、容量、保留策略、备份和高可用。
