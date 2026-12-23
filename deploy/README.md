# Linux / WSL2 容器部署

Linux 服务器和 WSL2 共用同一套 Compose 配置。为兼容已有数据卷，默认项目名沿用 `macallocator-wsl`。Compose 使用独立 PostgreSQL 18 数据卷，不读取或迁移宿主机数据库。默认访问地址为 **http://127.0.0.1:15058**，只绑定本机回环地址。

首次部署先完成 [Linux 前置安装](#linux-前置安装)，再根据服务器网络选择 [在线部署](#在线部署与更新) 或 [离线部署](#离线部署)。已完成离线部署的服务器可直接从 [本机验收](#本机验收) 和 [Nginx 反向代理](#nginx-反向代理) 开始。Windows 用户参阅 [WSL2 启动](#windows--wsl2-启动)。

## Linux 前置安装

以下命令适用于 **Ubuntu Server 24.04 LTS**，默认目录为 `/opt/macallocator`。其他发行版请按对应的 [Docker Engine 安装指南](https://docs.docker.com/engine/install/) 安装。已有可用 Docker 环境时直接检查依赖，避免重复安装或影响正在运行的容器。

### 安装基础工具

```sh
sudo apt-get update
sudo apt-get install -y ca-certificates curl openssl python3 util-linux tar coreutils
uname -m
```

脚本使用 Python 3 解析 Compose 配置，使用 `flock`（util-linux）防止重复部署，首次生成密钥需要 OpenSSL。`curl` 用于验收，`tar` 和 `sha256sum` 用于离线打包及校验。宿主机无需安装 .NET SDK、PostgreSQL 或 Node.js。

### 安装 Docker Engine 与 Compose 插件

以下步骤用于可联网的新 Ubuntu 主机，依据 [Docker 官方 Ubuntu 安装说明](https://docs.docker.com/engine/install/ubuntu/)。已有其他来源的 Docker 或 containerd 时先核对冲突包及现有业务，勿直接卸载。

```sh
sudo install -m 0755 -d /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
sudo chmod a+r /etc/apt/keyrings/docker.asc
. /etc/os-release
sudo tee /etc/apt/sources.list.d/docker.sources >/dev/null <<EOF
Types: deb
URIs: https://download.docker.com/linux/ubuntu
Suites: ${UBUNTU_CODENAME:-$VERSION_CODENAME}
Components: stable
Architectures: $(dpkg --print-architecture)
Signed-By: /etc/apt/keyrings/docker.asc
EOF
sudo apt-get update
sudo apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
sudo systemctl enable --now docker
```

**完全断网的主机**需预先通过内网软件源或离线安装介质准备上述工具和依赖。Docker 可按官方指南的 [DEB 包安装步骤](https://docs.docker.com/engine/install/ubuntu/#install-from-a-package) 获取与目标 Ubuntu 版本和 CPU 架构匹配的五个软件包。将它们和缺失的依赖放入专用目录后执行 `sudo apt-get install ./*.deb`，再启动 Docker。若需要反向代理，一并准备 Nginx 和证书。下文镜像包仅包含应用和 PostgreSQL。

### 检查部署账号与环境

后续示例假设部署账号可以访问本机 Docker。若遇到权限错误，按 [Docker 权限说明](https://docs.docker.com/engine/install/linux-postinstall/) 配置受信任的部署账号。Docker 用户组拥有相当于 root 的权限。使用同一账号和 Docker 上下文执行导入、部署、备份和更新。

```sh
docker info --format '{{.OSType}}/{{.Architecture}}'
docker compose version
docker compose up --help | grep -- '--wait-timeout'
python3 --version
flock --version
openssl version
df -h /opt /var/lib
```

确认引擎为 Linux，Compose 支持 `--wait-timeout`，磁盘能同时容纳镜像、数据库和备份。仅首次新建目录时执行以下命令。已有部署请进入原目录，保留原有权限。

```sh
sudo install -d -m 0750 -o "$(id -un)" -g "$(id -gn)" /opt/macallocator
```

## 在线部署与更新

在线构建需要能访问 Microsoft 容器镜像仓库、Docker Hub 和 NuGet。若目标机无法访问其中任一服务，建议使用下方离线流程。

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

## 离线部署

### 1. 在联网机器打包

在 Linux 或已开启 Docker 集成的 WSL Ubuntu 中，进入本次发布的源码根目录。两端执行 `uname -m` 核对架构，`x86_64` 对应 `linux/amd64`，`aarch64` 对应 `linux/arm64`。使用与目标机同架构的 Linux Docker 引擎构建。下面的命令只打包两个镜像、Compose 配置和必要脚本，排除开发机数据库、密钥和本地配置。

```sh
(
    set -eu
    docker compose build api
    docker compose pull db
    docker image inspect macallocator:local postgres:18 --format '{{.Os}}/{{.Architecture}} {{.Id}}'
    pkg=$(mktemp -d)
    docker image save -o "$pkg/images.tar" macallocator:local postgres:18
    tar -cf "$pkg/deploy.tar" compose.yaml deploy/init-secrets.sh deploy/10-create-app.sh deploy/linux/deploy.sh
    cd "$pkg"
    sha256sum images.tar deploy.tar > SHA256SUMS
    printf '离线包目录：%s\n' "$pkg"
)
```

将输出目录中的 `images.tar`、`deploy.tar`、`SHA256SUMS` 通过受信任的介质或 SCP 复制到目标机的独立目录。使用 SCP 时，在联网机器替换示例中的目录、账号和主机名。

```sh
cd /tmp/替换为上一步输出的目录名
ssh deploy@server 'mkdir -p ~/macallocator-release'
scp images.tar deploy.tar SHA256SUMS deploy@server:macallocator-release/
```

### 2. 在目标服务器校验、导入和启动

以下示例假设文件已放在 `~/macallocator-release`。更新前请保存旧版配置和镜像，并安排维护窗口。校验失败时停止部署并重新传输。

```sh
(
    set -eu
    cd "$HOME/macallocator-release"
    sha256sum -c SHA256SUMS
    docker image load -i images.tar
    docker image inspect macallocator:local postgres:18 --format '{{.Os}}/{{.Architecture}} {{.Id}}'
    tar -xf deploy.tar -C /opt/macallocator
    cd /opt/macallocator
    sh deploy/linux/deploy.sh --no-build
)
```

全新环境会自动创建密钥和数据卷，无需指定 `--init`。已有数据卷时，脚本复用服务器密钥并先备份数据库。每次离线升级都要加载新版镜像，单独替换脚本或重启容器不会更新应用。镜像包不包含历史分配记录，迁机前请阅读 [备份](#备份)。

### 3. 仅补齐拉取失败的 PostgreSQL 镜像

若报错包含 `failed to resolve reference docker.io/library/postgres:18` 或 `registry-1.docker.io ... i/o timeout`，且服务器已有本次构建的 `macallocator:local`，可只在联网机器执行 `docker pull postgres:18` 和 `docker image save -o postgres-18-linux-amd64.tar postgres:18`。此文件名示例适用于 x86_64。执行 `sha256sum postgres-18-linux-amd64.tar > postgres-18-linux-amd64.tar.sha256` 后将两个文件传到服务器，或直接使用已生成的同架构镜像及校验文件。

```sh
cd /tmp
sha256sum -c postgres-18-linux-amd64.tar.sha256 && docker image load -i postgres-18-linux-amd64.tar
cd /opt/macallocator
docker image inspect macallocator:local postgres:18 --format '{{.Os}}/{{.Architecture}} {{.Id}}'
docker context show
docker volume ls
sh deploy/linux/deploy.sh --no-build
```

若脚本提示已有密钥但找不到数据卷，先核对目标卷名称和 Docker 上下文。**仅在确认属于首次安装中断且无历史数据时**，执行 `sh deploy/linux/deploy.sh --no-build --init`。有历史记录时请恢复原卷或备份，切勿用新空库继续发号。

## 本机验收

```sh
cd /opt/macallocator
docker compose ps --all
curl -fsS http://127.0.0.1:15058/health/ready
curl -sS -o /dev/null -w '%{http_code}\n' http://127.0.0.1:15058/api/v1/mac-pools
```

就绪接口应返回 `Healthy`，未携带密钥的地址池查询应返回 `401`。在受信任的服务器终端执行 `cat .secrets/Authentication__AdminApiKey && echo` 获取当前管理员密钥。避免在共享屏幕、工单或日志中显示密钥。若仅需临时访问，可在客户端执行 `ssh -N -L 15060:127.0.0.1:15058 deploy@server`，保持连接并访问 `http://127.0.0.1:15060/admin`。

## Nginx 反向代理

本节采用 **同一台 Linux 宿主机上的 Nginx**。浏览器和 WPF 通过 HTTPS 访问 Nginx，Nginx 转发到 `http://127.0.0.1:15058`。保留 Compose 的回环绑定。若 Nginx 在另一个容器中，容器内的 `127.0.0.1` 指向它自身，不能直接套用本节配置。

### 1. 安装并准备域名、证书

先完成 [本机验收](#本机验收)。如果只需给已运行的离线环境加代理，**无需重新构建或部署 MacAllocator**。

```sh
sudo apt-get install -y nginx
nginx -v
sudo ss -ltnp | grep -E ':(80|443|15058)\b'
sudo install -d -m 0750 /etc/nginx/ssl
```

断网服务器使用内网源或离线软件包安装。示例用到 Nginx 1.19.3 起支持的 [proxy_cookie_flags](https://nginx.org/en/docs/http/ngx_http_proxy_module.html#proxy_cookie_flags)。已有站点时先核对端口、站点名和配置文件，避免覆盖其他业务。

1. 将示例域名 `macapi.example.com` 全部替换成实际域名，在内网 DNS 中解析到服务器 IP。
2. 按 [Nginx HTTPS 证书说明](https://nginx.org/en/docs/http/configuring_https_servers.html) 准备包含该域名的 PEM 证书链和对应私钥。企业 CA 签发时，在浏览器和 WPF 所在电脑上安装受信任的企业根证书。
3. 以下示例从受控目录安装证书。替换源文件路径，私钥仅允许 root 读取。

```sh
sudo install -m 0644 /path/to/fullchain.pem /etc/nginx/ssl/macallocator.crt
sudo install -m 0600 /path/to/privkey.pem /etc/nginx/ssl/macallocator.key
```

### 2. 配置 HTTPS 站点

使用 `sudoedit /etc/nginx/conf.d/macallocator.conf` 写入以下配置。确认 `nginx.conf` 的 `http` 块加载了 `/etc/nginx/conf.d/*.conf`。若修改了 `MACALLOCATOR_PORT`，同步替换 `proxy_pass` 里的端口。

```nginx
server {
    listen 443 ssl;
    server_name macapi.example.com;

    ssl_certificate     /etc/nginx/ssl/macallocator.crt;
    ssl_certificate_key /etc/nginx/ssl/macallocator.key;
    ssl_protocols TLSv1.2 TLSv1.3;

    access_log /var/log/nginx/macallocator-access.log;
    error_log  /var/log/nginx/macallocator-error.log;
    client_max_body_size 2m;

    location / {
        proxy_pass http://127.0.0.1:15058;
        proxy_http_version 1.1;
        proxy_set_header Host macapi.example.com;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $remote_addr;
        proxy_set_header X-Forwarded-Proto $scheme;

        proxy_redirect http://macapi.example.com/ https://macapi.example.com/;
        proxy_cookie_flags ~ secure;
        proxy_cache off;
        proxy_connect_timeout 10s;
        proxy_send_timeout 60s;
        proxy_read_timeout 60s;
    }
}
```

`location /` 保留后台、静态资源、健康检查和业务 API 的路径。Nginx 默认转发 `X-Admin-Key` 和 `Idempotency-Key`，不要在代理里写死密钥或将这两个请求头记入日志。客户端直接使用 HTTPS，示例不需要开放 80 端口。

当前 Compose 关闭应用内 HTTPS 重定向，应用尚未配置 `UseForwardedHeaders()`。上面的 `proxy_redirect` 处理指向本站的绝对 HTTP 跳转，`proxy_cookie_flags` 给 Cookie 加上 Secure 标记。应用内看到的协议仍为 HTTP，客户端 IP 以 Nginx 访问日志为准。若后续业务依赖原始协议或 IP，请按 [ASP.NET Core 可信代理指南](https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0) 配置可信代理地址和中间件。

### 3. 检查配置并开放访问

```sh
sudo nginx -t && sudo systemctl enable --now nginx && sudo systemctl reload nginx
sudo systemctl status nginx --no-pager
```

如果已启用 UFW，按实际受信任的网段放行 HTTPS。例如办公网为 `192.168.1.0/24` 时执行下列命令。检查已有规则和上游防火墙，避免其他规则对公网开放管理接口。无需放行 15058 或 5432。

```sh
sudo ufw status
sudo ufw allow from 192.168.1.0/24 to any port 443 proto tcp
```

### 4. 从客户端验收

从已信任证书且能解析域名的电脑执行以下命令。Windows PowerShell 中可使用 `curl.exe`。

```sh
curl -fsS https://macapi.example.com/health/ready
curl -sS -D - -o /dev/null https://macapi.example.com/admin
curl -sS -o /dev/null -w '%{http_code}\n' https://macapi.example.com/api/v1/mac-pools
```

预期依次是 `Healthy`、跳转至 HTTPS 登录页和 `401`。浏览器打开 `https://macapi.example.com/admin` 登录，确认看板和样式加载正常。WPF 的 `MacAllocatorClient` 根地址填 `https://macapi.example.com`，无需追加 `/admin` 或 `/api/v1`。调用 `GetMacPoolsAsync` 可只读验证密钥。

| 现象 | 排查方法 |
| --- | --- |
| 连接超时 | 核对 DNS、监听端口、客户端路由与防火墙规则。 |
| `502 Bad Gateway` | 在服务器执行本机验收，核对上游地址与端口，检查 `sudo tail -n 50 /var/log/nginx/macallocator-error.log`。 |
| `503` 或就绪检查失败 | 在项目目录运行 `docker compose logs --tail 100 db migrate api`，检查数据库连接与迁移。 |
| 登录跳回 HTTP 或会话丢失 | 核对配置中所有域名、`Location` 和 Cookie 的 Secure 标记，确认访问的是 HTTPS 站点。 |
| WPF 证书校验失败 | 核对证书域名、有效期、完整证书链及客户端根证书信任，保留证书校验。 |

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
