# SigNoz Community 本地部署

**解决什么问题**　应用已能发送 OpenTelemetry 数据，本地还需要接收、存储和查询这些数据的服务。用仓库的 [Docker Compose 配置](../Deployment/Observability/compose.yaml) 可以在本机启动 Collector、ClickHouse 和 SigNoz Community。

**场景示例**　在本机联调一个会写日志的接口时，[启用链路和日志](Observability.md#从本机开始)，把 WebAPI 的 OTLP gRPC 地址指向 `http://127.0.0.1:14317`。调用一次接口后，打开[本机面板](http://127.0.0.1:18080/)，在 Traces 找到这次请求，再用它的 `TraceId` 在 Logs 中查找相关日志。

面板和两个接收端口只绑定本机 IPv4 回环地址，接收端未配置 TLS 或身份认证。请勿直接将这些端口开放到公网。已有 OTLP 接收端时，可直接[配置宿主](Observability.md#从本机开始)。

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

直接在本机运行 WebAPI 或 TaskService 时，按 [OpenTelemetry 本机接入示例](Observability.md#从本机开始) 填写服务名和地址。示例使用 gRPC，首次接入无需追踪附表。若选 HTTP/Protobuf，将 `Otlp:Protocol` 设为 `HttpProtobuf`，`Otlp:Endpoint` 设为 `http://127.0.0.1:14318`，框架会追加各信号的路径。

若应用容器与 Collector 在同一个 Compose 默认网络内，使用 `http://collector:4317`（gRPC）或 `http://collector:4318`（HTTP/Protobuf）。容器内的 `127.0.0.1` 指向容器自身。需要跨进程查看任务和广播时，继续[开启上下文传播](Observability.md#接通队列与广播)。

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
