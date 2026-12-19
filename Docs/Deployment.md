# 部署配置生成器

**解决什么问题**　同一个环境的域名、端口和部署目录会出现在 Nginx、systemd 和流水线配置中。`Deployment` 从一份配置生成这些文件，减少逐个修改时漏改地址或端口的风险。

**场景示例**　准备一套测试环境时，管理页面和 API 都需要使用测试域名。先在 `deploysettings.json` 中填写域名、证书路径和监听端口，再生成文件，核对 Nginx 转发地址与对应服务的监听端口是否一致。

生成器输出以下文件。

- Nginx 主配置参考文件
- Admin.App、Admin.WebAPI、Client.WebAPI 的 Nginx 配置
- Admin.WebAPI、Client.WebAPI、TaskService 的 systemd 服务配置
- systemd 服务启用与启动命令
- 数据库、业务 Redis 和共享组件连接的环境变量示例
- Admin.App、Admin.WebAPI、Client.WebAPI、TaskService 的云效流水线 YAML

生成器只负责生成文件，不会连接服务器、复制文件、安装服务或执行部署命令

[OpenTelemetry](Observability.md#配置参考) 默认关闭。三个业务宿主已预设服务名，启用后通过 `HttpProtobuf` 上报。基础配置指向 `http://127.0.0.1:4318`，`Development` 环境覆盖为 `https://localhost:4318`。生成器不部署 `Observability.Server`，也不初始化观测库。使用内置方案时，先按[接入清单](ObservabilityServer.md#接入清单)单独部署接收端，再配置需要采集的宿主。

接收端在其他机器或容器时，用 `OpenTelemetry__Otlp__Endpoint` 指定可访问的 HTTPS 基础地址。按 [systemd 采集密钥](#systemd-采集密钥)配置 `X-Api-Key`，不要把接收端的数据库写连接分发给采集宿主。若使用 [SigNoz](SigNoz.md#接入宿主)，更换 OTLP 目标和认证配置；仓库中的 Compose 仅用于本机联调。跨进程追踪所需的[附表](RepositoryTool.md#追踪附表)由对应数据库的迁移入口管理。

## 快速使用

1. 修改 `Deployment/deploysettings.json`，并确认 `Deployment/Generated` 中没有需要保留的手工改动或额外文件
2. 在解决方案根目录执行：

   ```bash
   dotnet run --project Deployment
   ```

3. 在 `Deployment/Generated` 中查看生成结果

生成器不接受启动参数，固定读取 `deploysettings.json` 和 `Templates`。生成过程会先在临时目录中完成，只有全部文件生成成功后才会完整替换现有 `Generated`，配置或模板错误不会留下不完整的生成结果

## 运行环境

### 生成器运行环境

- .NET 11 SDK
- 在 Windows、macOS 或 Linux 上均可运行

### 目标服务器环境

- Linux x64
- Nginx
- systemd
- `tar`

当前生成的 Nginx、systemd 和云效流水线配置面向 Linux 服务器，其中 Admin.WebAPI、Client.WebAPI 和 TaskService 使用 `linux-x64` 自包含发布

## 目录结构

```text
Deployment/
├─ Generated/
│  ├─ nginx/
│  ├─ service/
│  └─ yunxiao/
├─ Observability/
│  ├─ compose.yaml
│  ├─ collector.yaml
│  ├─ clickhouse.xml
│  ├─ histogram.xml
│  └─ keeper.xml
├─ Templates/
│  ├─ nginx/
│  ├─ service/
│  └─ yunxiao/
├─ Deployment.csproj
├─ DeploymentSettings.cs
├─ Program.cs
└─ deploysettings.json
```

- `deploysettings.json`：需要维护的部署参数
- `Observability` 供 [SigNoz Community 本地部署](SigNoz.md) 使用，独立于生成器，不写入 `Generated`
- `Templates`：生成文件使用的模板
- `Generated`：最终生成结果

不要直接修改 `Generated` 中的文件。生成器每次运行都会使用当前配置和模板完整替换该目录，其中自行添加的额外文件也会被删除

## 业务与共享组件连接

systemd 服务按顺序读取 `<DeployRoot>/config/shared.env` 和各宿主的 `client-webapi.env`、`admin-webapi.env`、`task-service.env`。文件可选，后者覆盖前者；没有文件时仍使用应用现有配置。真实连接放在服务器配置中，不加入 deploysettings.json 或提交到仓库

生成的 `service/<project>-runtime.env.example` 列出可用环境变量，包含占位值，不会被服务自动加载。按实际环境填写后再建立对应 env 文件，并将权限限定为服务账号可读

- `redisConnection` 及业务数据库按模块隔离，同模块各宿主与 Worker 副本保持一致
- `idRedisConnection` 用于所有共享 ID 实例的节点协调，不跟随业务 Redis 库编号隔离
- 共享日志库使用一致的 `logConnection`、`logRedisConnection` 和 `DatabaseIdentity:Log`；各宿主使用稳定 Project，同 Project 保留期一致
- Redis 广播需要互通时使用相同 `eventBusRedisConnection`、库编号、Scope 和保留期；数据库广播使用共同的 `eventBusConnection`
- `dbReadConnection` 对应本业务写库，`logReadConnection` 对应日志写库，不能将日志查询默认路由到业务读库
- 仅需在管理后台查询自研接收端的数据时，给 `Admin.WebAPI` 单独设置 `ConnectionStrings__observabilityReadConnection`。该连接留空时不启用观测查询，不会回退到业务库或日志库

各上下文的数据源和连接池由 Npgsql 提供程序按连接配置管理，不能简单按上下文数量推算连接池数量。示例中的连接上限需要结合实际连接池、副本数量和数据库容量调整。配置生成不创建数据库结构、不执行迁移，也不安装这些 env 文件。部署前分别通过 [数据库工具](RepositoryTool.md) 准备所需业务、日志和事件模型

## systemd 采集密钥

[systemd 环境变量](https://www.freedesktop.org/software/systemd/man/latest/systemd.exec.html#Environment=)的名称不能包含连字符。不要将 PowerShell 示例的 `OpenTelemetry__Otlp__Headers__X-Api-Key` 写入 `EnvironmentFile`，也不要将请求头改成 `X_Api_Key`。普通开关 `OpenTelemetry__Enabled=true` 和目标地址仍可放在对应宿主的环境文件中。

在服务器上，由部署系统把下列配置合并到**采集宿主**工作目录中的 `appsettings.Production.json`。如果运行环境不是 `Production`，改用实际的 `appsettings.{Environment}.json`，注意 Linux 文件名区分大小写。

```json
{
  "OpenTelemetry": {
    "Otlp": {
      "Headers": {
        "X-Api-Key": "<替换为接收端密钥>"
      }
    }
  }
}
```

仅向需要上报的宿主提供密钥。配置文件应由部署账号管理，只允许对应服务账号和管理员读取，不放入仓库、发布包或 `Admin.App` 静态目录。部署替换工作目录时，在启动前重新挂载或注入配置。重启宿主后用新请求确认管理端收到数据；切换目标时移除旧平台的请求头。

## 配置说明

配置文件位于：

```text
Deployment/deploysettings.json
```

仓库中提交的是 Demo 数据，使用前应先将其修改为当前项目的部署信息

下面各示例展示对应配置节，应合并到同一个 `deploysettings.json` 根对象中，不要用单节示例覆盖整个配置文件

### ProjectName

```json
{
  "ProjectName": "demo"
}
```

项目名称用于生成文件名、systemd 服务名、日志标识和云效制品文件名

允许使用：

- 英文字母
- 数字
- 中间连字符

项目名称必须以字母或数字开头和结尾，生成文件名时会自动转换为小写

### Host

```json
{
  "Host": {
    "AdminApp": {
      "Domain": "admin.example.com",
      "CertificateFile": "ssl/admin.example.com.pem",
      "CertificateKeyFile": "ssl/admin.example.com.key"
    },
    "AdminWebAPI": {
      "Domain": "admin-webapi.example.com",
      "CertificateFile": "ssl/admin-webapi.example.com.pem",
      "CertificateKeyFile": "ssl/admin-webapi.example.com.key"
    },
    "ClientWebAPI": {
      "Domain": "client-webapi.example.com",
      "CertificateFile": "ssl/client-webapi.example.com.pem",
      "CertificateKeyFile": "ssl/client-webapi.example.com.key"
    }
  }
}
```

每个宿主分别配置域名、证书和证书私钥

如果三个域名使用同一张通配证书，可以在三个节点中填写相同的证书路径。如果使用独立证书，则分别填写对应路径

`Domain` 只填写域名，不包含 `http://`、`https://`、请求路径或末尾 `/`

证书路径会直接写入 Nginx 配置，应与服务器上的实际位置保持一致

### Port

```json
{
  "Port": {
    "AdminWebAPI": 30011,
    "ClientWebAPI": 30012
  }
}
```

两个端口必须满足以下要求：

- 位于 `1` 到 `65535` 之间
- 不能使用相同端口

服务只监听服务器回环地址 `127.0.0.1`，由 Nginx 对外提供访问入口

### DeployRoot

```json
{
  "DeployRoot": "/var/appdata/demo"
}
```

服务器上的项目部署根目录。四个项目使用以下固定子目录：

```text
/var/appdata/demo/adminapp
/var/appdata/demo/adminwebapi
/var/appdata/demo/clientwebapi
/var/appdata/demo/taskservice
```

部署根目录必须满足以下要求：

- 必须是非根目录的 Linux 绝对路径
- 路径段只能包含英文字母、数字、点、下划线和中间连字符
- 不能包含 `.` 或 `..` 路径段
- 可以在末尾保留一个 `/`，生成文件时会自动移除

### YunXiao

```json
{
  "YunXiao": {
    "Codeup": {
      "Name": "DemoProject",
      "Endpoint": "https://codeup.aliyun.com/example/demo-project.git",
      "Branch": "main",
      "ServiceConnection": "demo-service-connection"
    },
    "MachineGroup": "demo-machine-group"
  }
}
```

| 配置项 | 说明 |
|---|---|
| `Codeup.Name` | 云效流水线中的代码源名称 |
| `Codeup.Endpoint` | Codeup 仓库地址 |
| `Codeup.Branch` | 流水线构建分支 |
| `Codeup.ServiceConnection` | 云效代码源服务连接标识 |
| `MachineGroup` | 云效主机部署任务使用的机器组标识 |

## 生成结果

假设 `ProjectName` 为 `demo`，生成结果如下：

```text
Generated/
├─ nginx/
│  ├─ nginx.conf
│  ├─ demo-admin-app.conf
│  ├─ demo-admin-webapi.conf
│  └─ demo-client-webapi.conf
├─ service/
│  ├─ demo-admin-webapi.service
│  ├─ demo-client-webapi.service
│  ├─ demo-task-service.service
│  ├─ demo-runtime.env.example
│  └─ demo-install-services.txt
└─ yunxiao/
   ├─ demo-admin-app.yaml
   ├─ demo-admin-webapi.yaml
   ├─ demo-client-webapi.yaml
   └─ demo-task-service.yaml
```

## 首次部署准备

首次部署前，需要在目标服务器完成以下准备：

- 安装并启动 Nginx
- 创建 `DeployRoot` 配置对应的部署根目录
- 在部署根目录中创建 `adminapp`、`adminwebapi`、`clientwebapi` 和 `taskservice` 子目录
- 将 SSL 证书放到 Nginx 配置引用的位置
- 将生成的 systemd 服务文件复制到 `/etc/systemd/system`
- 执行 `systemctl daemon-reload` 使 systemd 加载服务配置
- 确认云效部署任务使用的账号可以操作部署目录和对应的 systemd 服务

`Generated/service/*-install-services.txt` 中的命令会直接启用并启动服务，因此执行前应确保对应发布文件已经部署到目标目录。如果通过云效完成首次发布，应先准备部署目录和 systemd 服务配置，再运行流水线解压制品并启动服务

## Nginx 配置

`Generated/nginx/nginx.conf` 是 Nginx 主配置参考文件，其中包含 API 配置依赖的 `$connection_upgrade` 定义

服务器已经存在 `/etc/nginx/nginx.conf` 时，应先对照并合并配置，不要未经确认直接覆盖

三个项目配置通常放入：

```text
/etc/nginx/conf.d/
```

同时需要将证书放到配置指定的位置。完成后可在服务器上检查并重载 Nginx：

```bash
sudo nginx -t
sudo systemctl reload nginx
```

## systemd 服务

先将三份 `.service` 文件复制到：

```text
/etc/systemd/system/
```

然后参考 `Generated/service/demo-install-services.txt` 执行服务重载、开机启用和启动命令

该 TXT 文件只提供命令，不会自动复制或安装 `.service` 文件

systemd 配置要求三个项目使用 Linux 自包含发布，并且发布目录中存在以下可执行文件：

```text
adminwebapi/Admin.WebAPI
clientwebapi/Client.WebAPI
taskservice/TaskService
```

## 云效流水线

`Generated/yunxiao` 下的四份 YAML 分别对应四个 Presentation 项目，可用于创建对应的云效流水线

流水线使用以下 SDK 镜像：

```text
mcr.microsoft.com/dotnet/sdk:11.0
```

Admin.App 流水线会在构建工作区中完成以下操作：

- 安装发布所需环境与 `wasm-tools`
- 将 `Presentation/Admin.App/Program.cs` 中的本地 API 地址替换为 `Host.AdminWebAPI.Domain`
- 发布 Blazor WebAssembly 静态文件

地址替换依赖 `Program.cs` 中存在完整的 `https://localhost:9833/` 字符串。如果以后修改了本地 API 地址或配置方式，需要同步调整 `Templates/yunxiao/Admin.App.yaml.template` 中的替换命令

首次安装 workload 可能耗时较长。如果 Admin.App 流水线超过默认的 5 分钟限制，可适当增加模板中的 `timeoutMinutes`

部署命令使用 `rm <项目目录>/*` 清理一级目录中的非隐藏文件和符号链接，不会匹配隐藏文件，已有子目录也会保留。这可以保留通过项目上传接口写入子目录的文件，但隐藏文件以及新版本中已经移除的旧子目录文件也会继续保留

清理完成后，部署命令会通过 `chmod 777 -R <项目目录>/*` 递归修改非隐藏文件和子目录的权限

## 修改模板

如需调整最终配置内容，应修改 `Templates` 中对应模板，然后重新运行生成器

模板占位符使用以下格式：

```text
{{Host.AdminApp.Domain}}
{{Port.AdminWebAPI}}
{{ProjectNameLower}}
```

生成器发现未替换占位符时会停止生成，并保留原有 `Generated` 结果
