# Linux / WSL2 容器部署

Linux 服务器和 WSL2 共用同一套 Compose 配置。为兼容已有数据卷，默认项目名沿用 `macallocator-wsl`。Compose 使用独立 PostgreSQL 18 数据卷，不读取或迁移宿主机数据库。默认访问地址为 **http://127.0.0.1:15058**，只绑定本机回环地址。

## Linux 一键部署与更新

目标机需要 Docker Linux 引擎、支持 `up --wait-timeout` 的 Docker Compose 插件、Python 3、`flock`（util-linux）和 OpenSSL。部署用户需要能访问本机 Docker 并写入项目目录。无需在宿主机安装 .NET SDK 或 PostgreSQL。在线构建需要能访问镜像仓库和 NuGet。

将项目源码复制到服务器，例如 `/opt/macallocator`。保留隐藏文件 `.dockerignore` 和脚本的 LF 换行。首次复制时排除本机的 `.env`、`.secrets/`、`backups/`、`bin/` 和 `obj/`。更新时保留服务器上的配置、密钥和备份，避免用空目录覆盖。

```sh
cd /opt/macallocator
sh deploy/linux/deploy.sh
```

- **首次安装**会构建应用镜像、生成随机密钥、启动数据库、执行迁移并检查 API 就绪状态。若迁移已有生产业务，请先停止原环境发号，恢复并核对历史记录和池游标后再允许新环境接收业务请求。
- **版本更新**使用同一条命令。先构建镜像，再暂停 API，用 `pg_dump -Fc` 备份到 `backups/macallocator-*.dump`，用 `pg_restore --list` 检查归档目录，然后迁移并启动 API。请安排维护窗口，定期将备份转存到异机并验证恢复。脚本不会自动删除旧备份。
- **端口配置**可在项目根目录的 `.env` 中设置 `MACALLOCATOR_PORT=15060`，之后每次部署都沿用此端口。不要随意更改 Compose 项目名或 Docker 上下文，避免连接到另一套卷。
- **异常处理**若有数据卷却缺密钥，请恢复原 `.secrets/`。若有密钥却找不到卷，先核查项目名、Docker 上下文和备份。只有确认需要创建空库时才加 `--init`。已有卷时脚本会拒绝此选项。
- **失败排查**备份失败会阻止迁移。迁移或启动失败时 API 可能保持停止，脚本不会自动恢复旧库。检查下列命令的输出，排除故障后重新部署。

```sh
docker compose ps --all
docker compose logs --tail 100 db migrate api
curl -fsS http://127.0.0.1:15058/health/ready
```

正常状态为 `db` 和 `api` 均显示 `healthy`，`migrate` 显示 `Exited (0)`，就绪接口返回 `Healthy`。修改过端口时请替换示例端口。

### 离线服务器

在与目标机 CPU 架构相同、能访问网络的 Linux Docker 环境中，从当前版本源码构建并保存镜像。

```sh
docker compose build api
docker compose pull db
docker image save -o /tmp/macallocator-images.tar macallocator:local postgres:18
```

将镜像包和同版本的 `compose.yaml`、`deploy/` 复制到目标机。进入目标项目目录，加载镜像后执行以下命令。

```sh
docker image load -i /tmp/macallocator-images.tar
sh deploy/linux/deploy.sh --no-build
```

镜像包不包含数据库和部署密钥。离线更新前先加载新版本镜像，否则会继续使用本机的旧版本。

## Windows / WSL2 启动

确保 Docker Desktop 已启动并使用 Linux containers。在 Windows PowerShell 7 的项目目录执行：

```powershell
# 在 Ubuntu 内生成随机部署密钥，重复运行会保留原有完整密钥。
wsl -d Ubuntu -- sh /mnt/e/git_rep/MacAllocator/deploy/init-secrets.sh
docker compose config --quiet
docker compose build api
docker compose up --detach --wait api
docker compose ps --all
Invoke-WebRequest http://localhost:15058/health/ready
```

Ubuntu 尚未启用 Docker Desktop WSL Integration 时，可以使用上述 Windows Docker CLI。容器仍运行在 Docker Desktop 的 WSL2 Linux 引擎，并不是独立运行在 Ubuntu 发行版中的 Docker daemon。可通过 `docker info --format '{{.KernelVersion}}'` 核实 WSL2 内核。

若以后启用 Docker Desktop → Settings → Resources → WSL Integration → Ubuntu，则可以在 Ubuntu 终端执行：

```sh
cd /mnt/e/git_rep/MacAllocator
sh deploy/linux/deploy.sh
```

## 服务与数据

部署后访问 [管理后台](http://127.0.0.1:15058/admin)，使用服务器上 `.secrets/Authentication__AdminApiKey` 对应的密钥登录。首次从无网页的旧版本升级时，请构建或导入新版镜像。容器采用进程内临时数据保护密钥，重启容器后旧会话失效。对外开放前请配置 HTTPS，并确保网关将正确的协议传递给应用。

- `db`：PostgreSQL 18。数据卷为 `macallocator-wsl_postgres_data`，挂载到 `/var/lib/postgresql`。不发布数据库端口。初始化创建普通 `macallocator` 登录角色作为数据库所有者，API 不使用 postgres 超级用户。
- `migrate`：一次性容器，等待数据库就绪后执行 `--migrate-db`，成功退出才允许 API 启动。不是每次 API 进程启动都自动迁移。
- `api`：Production 环境，非 root、只读根文件系统，仅 `/tmp` 可写。端口映射为 `127.0.0.1:15058 → 8080`。
- `/health/live`：进程存活；`/health/ready`：数据库连通且迁移已全部应用。Docker healthcheck 使用后者，不依赖 curl。
- Production 不公开 `/openapi/v1.json`；现有管理员鉴权保持生效。

此配置用于本机 WSL 开发部署，容器内显式关闭 HTTPS 重定向，避免没有证书和反向代理时产生错误重定向。面向网络部署前应接入 HTTPS 网关，并配置可信代理和转发头，不要直接将此回环 HTTP 配置改成公开发布。

如端口冲突，可先设置 `$env:MACALLOCATOR_PORT = '15060'` 再执行 Compose（Ubuntu 使用 `export MACALLOCATOR_PORT=15060`）。

## 密钥与请求

密钥位于 `.secrets/`，已被 Git 和镜像构建上下文排除。Compose 按文件挂载到 `/run/secrets`，应用通过 KeyPerFile 读取 `ConnectionStrings__MacAllocator`、`Authentication__AdminApiKey`。不会输出密钥到构建日志。

Linux 初始化目录权限为 0700，文件为 0644，便于容器非 root 用户读取单文件绑定挂载，其他主机用户不能遍历父目录。Windows 挂载目录的保护取决于 NTFS ACL；不要共享或提交 `.secrets`。文件配置优先于同名环境变量。

PowerShell 中使用已生成的管理员密钥进行请求，无需把密钥写到历史命令里：

```powershell
$headers = @{ 'X-Admin-Key' = [IO.File]::ReadAllText((Join-Path (Get-Location) '.secrets/Authentication__AdminApiKey')).Trim() }
Invoke-RestMethod http://localhost:15058/api/v1/address-blocks -Headers $headers
```

这是独立部署密钥，与 Windows 开发环境 user secrets 中的密钥不同。把 `MacAllocator.http` 的 HostAddress 改成 `http://localhost:15058` 即可联调；不要把真实密钥提交到请求文件。

保留 `.secrets` 和数据库卷，不要重新随机生成密码去连接旧数据卷：PostgreSQL 初始化脚本只在空卷执行，修改密码文件不会自动修改数据库角色密码。

## 更新、状态与停止

```powershell
docker compose build api
docker compose up --detach --wait api
docker compose ps --all
docker compose logs --tail 100 api migrate
docker compose stop
docker compose up --detach --wait api
```

应用镜像更新后，Compose 会按依赖执行迁移再启动 API。仅 `restart api` 不会应用新镜像或执行迁移。Docker Desktop 需保持运行；容器的 restart policy 不能代替 Windows/Docker Desktop 的启动。

`docker compose down` 会删除容器与项目网络，但保留数据库卷；**不要添加 `--volumes` / `-v`，也不要删除数据卷，否则会丢失永久分配历史。**

## 验证

可从 Windows PowerShell 7 执行：

```powershell
./deploy/Smoke-Test.ps1
```

脚本使用现有镜像创建临时 schema 和临时 API 容器（回环端口 15059），验证 Linux 迁移、管理员鉴权、连续分配、幂等重试、容量和 API 重启后持久化。验证完成删除临时容器和 schema，不向业务表写入示例地址块，不删除业务卷。端口冲突时使用 `-Port 15061`。

## 备份

在项目目录创建 `backups` 文件夹，再使用文本 SQL 导出（不要将运行中的 PostgreSQL 数据目录直接复制作为备份）：

```powershell
New-Item -ItemType Directory -Force backups | Out-Null
docker compose exec -T db pg_dump -U postgres -d macallocator --no-owner --no-acl > backups/macallocator.sql
```

备份和部署密钥应保存在另一台机器或受控备份存储中。上述导出覆盖业务数据库，不包含数据库角色密码。恢复到新实例后，必须核对备份之后已经发放的 MAC，再恢复发号，避免重复分配。容器镜像和本地数据卷不能替代异机备份。
