#!/bin/sh
# Run from any directory with: sh /path/to/MacAllocator/deploy/linux/deploy.sh
set -eu
umask 077

fail() {
    printf '部署中止：%s\n' "$*" >&2
    exit 1
}

init=false
build=true
for option in "$@"; do
    case "$option" in
        -h|--help)
            printf '%s\n' '用法：sh deploy/linux/deploy.sh [--init] [--no-build]' \
                '默认自动识别首次安装和更新。更新前暂停 API 并备份数据库。' \
                '--init 允许在已有完整密钥但没有数据卷时新建空库。' \
                '--no-build 使用已加载到本机的应用和 PostgreSQL 镜像，跳过构建。'
            exit 0 ;;
        --init) init=true ;;
        --no-build) build=false ;;
        *) fail '参数错误，请使用 --help。' ;;
    esac
done

cd "$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd -P)"
for tool in docker python3 flock; do
    command -v "$tool" >/dev/null 2>&1 || fail "缺少 $tool，请先安装。"
done
exec 9<.
flock -n 9 || fail '该目录已有部署任务或文件系统不支持 flock。'

compose() {
    docker compose -f compose.yaml "$@"
}

compose version >/dev/null || fail '请安装 Docker Compose 插件。'
[ "$(docker info --format '{{.OSType}}')" = linux ] || fail '请确认 Docker Linux 引擎已运行且当前用户有访问权限。'
compose up --help | grep -q -- '--wait-timeout' || fail '请升级 Docker Compose，当前版本缺少 --wait-timeout。'

# Read the resolved name, including Compose project overrides from .env.
volume=$(compose config --format json | python3 -c '
import json, sys
config = json.load(sys.stdin)
port = config["services"]["api"]["ports"][0]
if port["host_ip"] != "127.0.0.1" or not 1 <= int(port["published"]) <= 65535:
    sys.exit("请检查 MACALLOCATOR_PORT 和回环地址绑定。")
print(config["volumes"]["postgres_data"]["name"])
') || fail '无法解析 compose.yaml，请检查配置。'
[ -n "$volume" ] || fail '未找到 PostgreSQL 卷名。'
printf '目标 PostgreSQL 数据卷：%s\n' "$volume"
volumes=$(docker volume ls --format '{{.Name}}') || fail '无法查询 Docker 数据卷。'
existing=false
if printf '%s\n' "$volumes" | grep -Fxq -- "$volume"; then
    existing=true
    [ -d .secrets ] || fail '已有数据卷但缺少 .secrets，请恢复原密钥。'
    [ "$init" = false ] || fail '数据卷已存在，更新时请去掉 --init。'
elif [ -e .secrets ] && [ "$init" = false ]; then
    fail '已有密钥但找不到原数据卷。请检查 Docker 上下文、项目名及备份。仅在确定要新建空库时使用 --init。'
fi

if [ -e .secrets ]; then
    sh deploy/init-secrets.sh
else
    command -v openssl >/dev/null 2>&1 || fail '首次部署需要 openssl。'
fi
if [ "$build" = true ]; then
    printf '%s\n' '正在构建 API 镜像…'
    compose build api
else
    images=$(compose config --images)
    for image in $images; do
        docker image inspect "$image" >/dev/null || fail "缺少本机镜像 $image，请先加载镜像。"
    done
fi
[ -e .secrets ] || sh deploy/init-secrets.sh

partial=''
on_exit() {
    result=$?
    if [ -n "$partial" ]; then rm -f -- "$partial"; fi
    if [ "$result" -ne 0 ]; then
        printf '%s\n' '部署未完成，API 可能已停止。请检查 docker compose ps --all 和 docker compose logs --tail 100 db migrate api。请勿删除数据卷。' >&2
    fi
}
trap on_exit EXIT
trap 'exit 1' HUP INT TERM

if [ "$existing" = true ]; then
    mkdir -p backups
    partial=$(mktemp "backups/macallocator-$(date -u +%Y%m%dT%H%M%SZ)-XXXXXX")
    # Keep a running database intact until the pre-migration backup succeeds.
    running_db=$(compose ps --quiet --status running db)
    if [ -n "$running_db" ]; then
        compose up --detach --no-recreate --wait --wait-timeout 180 db
    else
        compose up --detach --force-recreate --wait --wait-timeout 180 db
    fi
    printf '%s\n' '暂停 API，备份迁移前的数据库…'
    compose stop api
    compose exec -T db pg_dump -U postgres -d macallocator -Fc > "$partial"
    compose exec -T db pg_restore --list < "$partial" >/dev/null
    backup="$partial.dump"
    mv -- "$partial" "$backup"
    partial=''
    printf '备份已保存：%s/%s\n' "$PWD" "$backup"
fi

printf '%s\n' '正在启动 PostgreSQL、执行迁移并等待 API 就绪…'
compose up --detach --no-build --wait --wait-timeout 180 api
compose exec -T api dotnet MacAllocator.dll --healthcheck
address=$(compose port api 8080)
compose ps --all
printf '部署完成。本机就绪检查：http://%s/health/ready\n' "$address"
