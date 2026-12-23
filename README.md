# MacAllocator

.NET 10 Minimal API，用于管理企业合法持有的 IEEE MAC 地址块。已实现地址块管理、地址池划分和启停，以及 MAC 永久分配、幂等重放和归属查询。

Linux 或已启用 Docker 集成的 WSL2 Ubuntu 可在仓库根目录执行 `sh deploy/linux/deploy.sh`。首次部署会初始化密钥和数据库，更新时会暂停 API 并备份数据库。默认容器 API 为 `http://localhost:15058`，使用独立 PostgreSQL 数据卷，与下述 Windows 本机开发数据库分离。

[Linux 前置安装](deploy/README.md#linux-前置安装) · [离线部署](deploy/README.md#离线部署) · [Nginx 反向代理](deploy/README.md#nginx-反向代理) · [备份](deploy/README.md#备份)

## WPF / C# 客户端

解决方案中的 [MacAllocator.Client](MacAllocator.Client/README.md) 面向 .NET Standard 2.0，可通过项目引用或本地 NuGet 包接入 WPF。它封装了地址管理、永久分配、绑定查询和服务健康检查。客户端仅通过 HTTP API 访问服务，无需连接 PostgreSQL。

## 管理后台

应用提供中文 Razor Pages 管理后台，Bootstrap 5 和图标随应用发布，无需访问外部 CDN。完成下方数据库和密钥配置后，运行 `dotnet run --launch-profile http`，打开 [本机管理后台](http://localhost:5058/admin)。容器使用 [Docker 管理后台](http://127.0.0.1:15058/admin)，更新旧版本需要重新构建镜像。

登录时只需输入当前环境的管理员密钥。开发环境读取 `Authentication:AdminApiKey`，容器使用 `.secrets/Authentication__AdminApiKey`。请勿输入 PostgreSQL 密码。不要把密钥放入网址、日志或请求示例。网络部署请使用 HTTPS。

1. 在 **IEEE 地址块** 登记企业持有的地址块，再点击 **划分地址池**，填写包含首尾的地址范围。
2. 在 **MAC 分配** 选择地址池，按行填写 `设备序列号,网口编号`，也可从表格粘贴两列。先预览设备和顺序，再点击 **确认永久分配**。同一表单重试沿用同一幂等键。网络中断后先核对申请历史。
3. 在 **绑定记录** 按完整 MAC、设备序列号或地址池查询，在 **申请历史** 查看成功申请及复用明细。看板按 UTC 汇总近 7 天新增数量，可分配数量仅统计启用池的剩余地址。
4. **系统设置** 显示数据库就绪状态、会话期限和密钥轮换说明。密钥在部署环境中管理，页面不显示或直接修改密钥。

网页会话使用 HttpOnly Cookie，30 分钟后到期。容器重启后需重新登录。API 继续独立校验 `X-Admin-Key`，浏览器 Cookie 不能代替 API 请求头。操作真实地址池会产生永久记录，功能验证请使用专用测试库。

## Windows 安装 PostgreSQL

1. 打开 [PostgreSQL 官方 Windows 下载页](https://www.postgresql.org/download/windows/)，进入其链接的 EDB 安装器下载页，选择 PostgreSQL 18 的 Windows x86-64 安装包。本项目也可使用 PostgreSQL 17。
2. 运行安装器，选择 **PostgreSQL Server**、**Command Line Tools**；可选 **pgAdmin 4**，无需 Stack Builder。
3. 记录超级用户 `postgres` 的密码；默认端口使用 `5432`，若被占用可改用其他端口，并同步修改下方连接字符串。其余使用默认值即可。
4. 安装后打开开始菜单中的 **SQL Shell (psql)**，按提示连接 `localhost`、`postgres` 数据库、`5432` 端口、`postgres` 用户，然后输入安装时设置的密码。若命令行找不到 `psql`，可使用完整路径：

```powershell
& 'C:\Program Files\PostgreSQL\18\bin\psql.exe' -h localhost -U postgres -d postgres
```

在 SQL Shell 中执行以下命令。`\password` 会交互式设置应用数据库用户的密码，不把真实密码写入本仓库：

```sql
CREATE ROLE macallocator LOGIN;
\password macallocator
CREATE DATABASE macallocator OWNER macallocator;
```

使用应用用户验证连接（会提示输入刚设置的密码）：

```powershell
& 'C:\Program Files\PostgreSQL\18\bin\psql.exe' -h localhost -U macallocator -d macallocator -c 'SELECT current_user, current_database();'
```

应用不需要使用 `postgres` 超级用户。地址范围约束只使用 PostgreSQL 内置 `int8range` 和 GiST，不需要安装扩展。

## 配置与启动

在 `E:\git_rep\MacAllocator` 打开 PowerShell，配置本地 user secrets。将连接字符串中的占位密码替换为上述应用用户密码；包含分号等特殊字符时按 Npgsql 连接字符串规则加双引号。

```powershell
dotnet user-secrets set 'ConnectionStrings:MacAllocator' 'Host=localhost;Port=5432;Database=macallocator;Username=macallocator;Password=替换为应用用户密码'

# 生成 256 位随机管理员密钥，存入本机 user secrets，不输出到终端。
$adminKey = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet user-secrets set 'Authentication:AdminApiKey' $adminKey

dotnet restore MacAllocator.csproj
dotnet build MacAllocator.csproj

# 显式创建表并应用迁移；执行成功后退出，不会启动 HTTP 服务。
dotnet run --launch-profile http -- --migrate-db

# 启动本机开发 API：http://localhost:5058
dotnet run --launch-profile http
```

数据库迁移也可使用项目本地 EF 工具；不需要全局安装：

```powershell
dotnet tool restore
dotnet ef database update
```

user secrets 只在本机 Development 环境加载，不会写入项目或随发布部署。部署时使用 `ConnectionStrings__MacAllocator`、`Authentication__AdminApiKey` 环境变量，并使用 HTTPS。管理员密钥至少 32 个字符，未配置、过短或错误时接口均返回 `401`。当前采用共享管理员密钥，尚无逐用户身份及操作审计；统一认证与审计在后续阶段补充。

服务不会自动建库或自动运行迁移。未安装 PostgreSQL 时仍可构建和运行无需数据库的测试；配置连接后数据库不可达或未初始化，涉及数据库的请求返回 `503`。`/health/live` 仅表示进程存活，不表示数据库就绪。

## 添加和查询 IEEE 地址块

管理员请求通过 `X-Admin-Key` 请求头鉴权。`MacAllocator.http` 读取 `MACALLOCATOR_ADMIN_KEY` 环境变量；可在编辑器进程启动前设置该变量，或者通过 HTTP 客户端私有环境配置提供密钥。不要将真实密钥写进请求文件。

在保存了 `$adminKey` 的 PowerShell 会话里，另开终端启动服务后可以执行：

```powershell
$headers = @{ 'X-Admin-Key' = $adminKey }
$body = @{
    name = '企业 MA-L 地址块'
    prefix = '00:11:22:00:00:00'
    prefixLength = 24
    registrationNumber = '替换为企业实际登记信息'
    notes = '示例前缀，请替换为企业合法持有的地址块'
} | ConvertTo-Json

$created = Invoke-RestMethod -Method Post -Uri 'http://localhost:5058/api/v1/address-blocks' -Headers $headers -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
$created
Invoke-RestMethod -Uri 'http://localhost:5058/api/v1/address-blocks?offset=0&limit=50' -Headers $headers
Invoke-RestMethod -Uri "http://localhost:5058/api/v1/address-blocks/$($created.id)" -Headers $headers
```

以上示例不代表企业拥有该前缀，生产数据必须使用企业实际获配的地址块。登记信息由管理员确认；服务验证格式和冲突，不对接 IEEE 权属核验。

| 接口 | 成功响应 | 说明 |
| --- | --- | --- |
| `POST /api/v1/address-blocks` | `201` + `Location` | 添加永久地址资源 |
| `GET /api/v1/address-blocks?offset=0&limit=50` | `200` 数组 | 按起始地址排序，limit 为 1–200 |
| `GET /api/v1/address-blocks/{id}` | `200` 对象 | 不存在返回 `404` |

创建响应示例（ID 和时间会变化）：

```json
{
  "id": "967095ce-f145-438c-aeb4-c763b6d61764",
  "name": "企业 MA-L 地址块",
  "prefix": "00:11:22:00:00:00",
  "prefixLength": 24,
  "blockType": "MA-L",
  "startAddress": "00:11:22:00:00:00",
  "endAddress": "00:11:22:FF:FF:FF",
  "capacity": 16777216,
  "registrationNumber": "企业实际登记信息",
  "notes": null,
  "createdAt": "2026-10-21T00:00:00+00:00"
}
```

输入前缀必须是补足 48 位的完整地址，可用冒号、短横线或连续 12 位十六进制；分隔符不能混用。输出统一大写冒号格式。支持 `/24`（MA-L，16,777,216 个）、`/28`（MA-M，1,048,576 个）和 `/36`（MA-S，4,096 个）。前缀之后的位必须全部为零，且必须是全局管理单播地址。

参数错误返回 `400`；任何相交范围（包括重复、包含、被包含）返回 `409`，业务错误码 `address_block_overlap`。数据库排斥约束保证并发添加也不会产生重叠。错误使用 Problem Details。地址块暂不提供修改范围或删除接口。

Development 的 OpenAPI 文档位于 `/openapi/v1.json`。原 `/weatherforecast` 示例已移除。

## 地址池划分

已有数据库的用户先停止开发服务（原终端按 Ctrl+C），然后应用新增迁移并重新启动。无需重新建库，已有 IEEE 地址块会保留：

```powershell
dotnet run --launch-profile http -- --migrate-db
dotnet run --launch-profile http
```

地址池接口均要求管理员 `X-Admin-Key`，与地址块接口相同。

| 接口 | 用途 |
| --- | --- |
| `POST /api/v1/mac-pools` | 从指定 IEEE 地址块内划分一个连续范围，返回 `201` 和 Location |
| `GET /api/v1/mac-pools` | 列表，支持 `addressBlockId`、`isEnabled`、`offset`、`limit` 筛选分页 |
| `GET /api/v1/mac-pools/{id}` | 查询一个池，未找到返回 `404` |
| `PATCH /api/v1/mac-pools/{id}` | 修改名称、备注或启用状态，返回更新后的池 |

创建请求示例（使用上一步创建地址块返回的 ID；以下范围仅适用于示例前缀，实际必须替换为企业地址块中的范围）：

```json
{
  "addressBlockId": "967095ce-f145-438c-aeb4-c763b6d61764",
  "name": "工厂 A 产线 1",
  "startAddress": "00:11:22:00:00:00",
  "endAddress": "00:11:22:00:00:FF",
  "notes": "首批 256 个地址",
  "isEnabled": true
}
```

起止地址均包含在池内；支持单地址池，无需按 IEEE 前缀边界划分。服务会校验起止顺序和父地址块的完整包含关系。创建后，池的归属、范围和创建时间固定；没有调整范围、移动归属、删除或回收接口。停用的池仍占用原范围，不能据此创建重叠池。

响应包含 `capacity`（总容量）、`allocatedCount`（已消耗游标数量）、`remainingCount`（剩余容量）、`nextAddress`（下一个可分配地址）和 `isEnabled`。新池初始已分配数为 0，剩余容量等于总容量；耗尽时 `nextAddress` 为 null。停用不会改变容量统计。游标只能由分配事务推进，管理 API 不允许手工修改。

PATCH 仅接受 `name`、`notes`、`isEnabled`，至少指定一个字段。省略字段保持原值；显式 `"notes": null` 清空备注。未知字段（包括范围、所属地址块或游标）返回 `400`，不会被悄悄忽略。

```json
{ "isEnabled": false }
```

```json
{ "name": "工厂 A 备用线", "notes": null, "isEnabled": true }
```

可在前述 PowerShell 会话中继续执行（`$headers` 包含管理员密钥，`$created` 为已创建的 IEEE 地址块）：

```powershell
$poolBody = @{
    addressBlockId = $created.id
    name = 'Factory A'
    startAddress = '00:11:22:00:00:00'
    endAddress = '00:11:22:00:00:FF'
} | ConvertTo-Json
$pool = Invoke-RestMethod -Method Post -Uri 'http://localhost:5058/api/v1/mac-pools' -Headers $headers -ContentType 'application/json' -Body $poolBody
Invoke-RestMethod -Uri "http://localhost:5058/api/v1/mac-pools?addressBlockId=$($created.id)&isEnabled=true" -Headers $headers
Invoke-RestMethod -Method Patch -Uri "http://localhost:5058/api/v1/mac-pools/$($pool.id)" -Headers $headers -ContentType 'application/json' -Body '{"isEnabled":false}'
```

父地址块不存在返回 `404` / `address_block_not_found`；越界、反向范围及参数错误返回 `400`；范围相交返回 `409` / `mac_pool_overlap`。并发创建也由 PostgreSQL GiST 排斥约束保证不重叠。相邻的 `[00,7F]`、`[80,FF]` 可分别创建，但共享同一个边界地址的池会冲突。

数据库使用复合外键绑定父地址块的真实边界，加 CHECK 约束保证包含关系；即使绕过 API，也不能伪造父范围或创建越界池。触发器防止修改池范围或回退分配游标。迁移请使用 EF migrations，不能用 `EnsureCreated` 替代，因为后者不会安装自定义排斥约束和触发器。

## MAC 永久分配

升级现有数据库时先停止原服务，再执行迁移并启动：

```powershell
dotnet run --launch-profile http -- --migrate-db
dotnet run --launch-profile http
```

新增接口继续要求管理员 `X-Admin-Key`。当前所有使用共享管理员密钥的请求都归属于同一个 `administrator` 身份，因此共享幂等键命名空间；调用方 ID 从认证身份读取，不接受客户端自行指定。尚未引入独立产线账号或按池授权。

| 接口 | 用途 |
| --- | --- |
| `POST /api/v1/allocations` | 为设备网口永久分配 MAC，必须带 `Idempotency-Key` |
| `GET /api/v1/allocations/{id}` | 查询一次成功申请的完整结果，含原始顺序 |
| `GET /api/v1/assignments?deviceSerial=SN1` | 按设备查询，支持 `poolId`、`offset`、`limit`（1–200） |
| `GET /api/v1/assignments/{mac}` | 按 MAC 查询归属，接受三种完整 MAC 输入格式 |

分配请求示例（把 poolId 替换为创建地址池返回的真实 ID）：

```http
POST /api/v1/allocations
X-Admin-Key: <管理员密钥>
Idempotency-Key: factory-a-order-20261021-001
Content-Type: application/json

{
  "poolId": "967095ce-f145-438c-aeb4-c763b6d61764",
  "interfaces": [
    { "deviceSerial": "SN202610210001", "interfaceIndex": 0 },
    { "deviceSerial": "SN202610210001", "interfaceIndex": 1 }
  ]
}
```

首次发放返回 `201` 和 Location，响应示例：

```json
{
  "allocationId": "e47d485c-6d6d-4d4b-8788-e9db7c914fc2",
  "poolId": "967095ce-f145-438c-aeb4-c763b6d61764",
  "reusedExisting": false,
  "createdAt": "2026-10-21T00:00:00+00:00",
  "assignments": [
    {
      "deviceSerial": "SN202610210001",
      "interfaceIndex": 0,
      "mac": "00:11:22:00:00:00",
      "poolId": "967095ce-f145-438c-aeb4-c763b6d61764",
      "originalAllocationId": "e47d485c-6d6d-4d4b-8788-e9db7c914fc2",
      "createdAt": "2026-10-21T00:00:00+00:00"
    },
    {
      "deviceSerial": "SN202610210001",
      "interfaceIndex": 1,
      "mac": "00:11:22:00:00:01",
      "poolId": "967095ce-f145-438c-aeb4-c763b6d61764",
      "originalAllocationId": "e47d485c-6d6d-4d4b-8788-e9db7c914fc2",
      "createdAt": "2026-10-21T00:00:00+00:00"
    }
  ]
}
```

规则：

- 每次申请 1–1000 个网口。设备序列号去除首尾空白后为 1–200 字符，禁止控制字符，区分大小写；网口编号必须显式指定，为 0–65535。
- 同一请求内不能出现重复设备网口。设备序列号和网口编号构成全局唯一业务键，MAC 在数据库中也全局唯一。
- 对全部未分配的网口，按请求数组顺序发放连续 MAC。批量容量不足不部分发放；任何写入失败均回滚申请、明细和游标。
- 若全部网口已绑定且都属于所选地址池，用新幂等键申请会创建一条复用记录并返回 `200` / `reusedExisting: true`，不消耗容量；地址和首次绑定时间保持原值。此类复用结果不保证连续，因为网口可能来自不同历史批次。
- 部分已分配返回 `409` / `partial_device_assignment`，请将已绑定和新网口拆成独立请求；任何网口属于其他池返回 `409` / `device_interface_pool_conflict`。
- 新分配要求池启用且容量足够；停用或耗尽后，原请求重放和全部已有绑定的查询式复用仍可成功。
- 地址永久绑定，不提供释放、回收、修改或删除接口。数据库触发器也拒绝修改或删除申请、绑定及申请明细；通过外键阻止删除有分配历史的池。

幂等行为：

- `Idempotency-Key` 为 1–128 个无空格的可打印 ASCII 字符，同一认证调用身份内永久保留。每个新的业务批次使用新的键。
- 同键、同一规范化请求返回 `200`，响应体与原成功结果一致；不会再分配地址，也不会新增申请记录。
- 同键但 poolId、网口列表或数组顺序变化，返回 `409` / `idempotency_key_conflict`。序列号首尾空白会先规范化，所以仅此类差异不构成内容变化。
- 失败并回滚的请求不占用幂等键。网络超时或响应丢失时，应先使用原键和原内容重试，不能直接换键再次申请。
- 多实例通过 PostgreSQL 事务级幂等 advisory lock、地址池行锁与唯一约束协调。跨池争抢同一设备网口时，失败事务完整回滚；数据库死锁/序列化冲突最多内部重试 2 次，仍冲突返回 `409` / `allocation_concurrency_conflict`，可使用原键重试。

其他错误：父池不存在 `404` / `mac_pool_not_found`；停用 `409` / `mac_pool_disabled`；容量不足 `409` / `mac_pool_exhausted`；输入不合法 `400`；数据库不可用 `503`。错误统一使用 Problem Details。

每个成功新请求永久保存认证调用身份、幂等键、请求摘要、追踪编号和时间，形成分配审计记录；每个绑定保存首次申请 ID。重放不新增审计记录，失败申请仅进入运行日志。数据库备份须同时保留分配记录和池游标，恢复旧备份后应先核对备份之后发出的地址，再恢复发号，避免复用已发放的 MAC。

PowerShell 示例（沿用已有 `$headers` 与 `$pool`）：

```powershell
$allocationHeaders = @{ 'X-Admin-Key' = $headers['X-Admin-Key']; 'Idempotency-Key' = 'factory-a-order-001' }
$allocationBody = @{
    poolId = $pool.id
    interfaces = @(
        @{ deviceSerial = 'SN202610210001'; interfaceIndex = 0 }
        @{ deviceSerial = 'SN202610210001'; interfaceIndex = 1 }
    )
} | ConvertTo-Json -Depth 4
$allocation = Invoke-RestMethod -Method Post -Uri 'http://localhost:5058/api/v1/allocations' -Headers $allocationHeaders -ContentType 'application/json' -Body $allocationBody
Invoke-RestMethod -Uri "http://localhost:5058/api/v1/allocations/$($allocation.allocationId)" -Headers $headers
Invoke-RestMethod -Uri 'http://localhost:5058/api/v1/assignments?deviceSerial=SN202610210001' -Headers $headers
```

## 测试

```powershell
dotnet test tests/MacAllocator.Tests/MacAllocator.Tests.csproj
```

默认执行 MAC 解析、边界、前缀、管理员鉴权、池参数、分配批量限制、幂等请求头及 PATCH 字段限制和数据库不可用响应测试，无需 PostgreSQL。真实 PostgreSQL 集成测试在没有指定测试连接时会明确标记跳过。

安装 PostgreSQL 后，为应用用户额外创建一个专用测试数据库（使用 `postgres` 用户执行）：

```sql
CREATE DATABASE macallocator_tests OWNER macallocator;
```

在 PowerShell 配置测试连接并执行：

```powershell
$env:MACALLOCATOR_TEST_CONNECTION = 'Host=localhost;Port=5432;Database=macallocator_tests;Username=macallocator;Password=替换为应用用户密码'
dotnet test tests/MacAllocator.Tests/MacAllocator.Tests.csproj
Remove-Item Env:MACALLOCATOR_TEST_CONNECTION
```

集成测试为每个测试创建随机 schema，执行真实迁移、HTTP 添加查询、并发冲突、包含范围与相邻范围验证，以及地址池越界、容量、启停、筛选、重启持久化和游标保护验证。永久分配测试还覆盖多实例同键重放、并发连续发号、跨池竞争、部分已绑定、耗尽、数据库故障注入后的整体回滚、永久记录保护和 1000 项批量边界。最后删除测试 schema。测试用户需要该数据库的 CREATE 权限；不要将测试连接指向生产数据库。

## 常见问题

- **连接被拒绝**：检查 Windows 服务中的 PostgreSQL 服务是否运行，以及连接字符串端口是否与安装时一致。
- **密码认证失败**：连接使用 `macallocator` 用户的密码，不是 `postgres` 用户的密码。
- **返回 503**：检查数据库连接，并执行 `dotnet run --launch-profile http -- --migrate-db`；命令行显示迁移错误时先解决后再启动服务。
- **返回 401**：确认管理员密钥至少 32 字符，请求头与配置完全一致，且当前环境能读取对应配置。
- **HTTPS 开发证书错误**：运行 `dotnet dev-certs https --trust` 后使用 HTTPS profile；本机 HTTP profile 供开发联调使用。

参考：[PostgreSQL Windows 安装](https://www.postgresql.org/download/windows/)、[Npgsql EF Core 10](https://www.npgsql.org/efcore/release-notes/10.0.html)。
