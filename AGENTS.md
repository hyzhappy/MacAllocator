# MacAllocator 仓库协作指南

MacAllocator 使用 ASP.NET Core Minimal API（.NET 10）、EF Core 和 PostgreSQL，管理企业合法持有的 IEEE 地址块、地址池和设备网口的永久 MAC 绑定。修改分配逻辑或迁移数据时，首要目标是防止同一 MAC 被重复发放。

## 代码结构

| 位置 | 职责 |
| --- | --- |
| `Program.cs` | 注册服务、中间件和路由，处理数据库迁移与容器健康检查命令 |
| `Contracts/`、`Endpoints/` | 定义请求和响应，处理参数校验、授权要求与 HTTP 状态码 |
| `Domain/` | 定义 MAC 地址、IEEE 地址块、地址池、分配申请和绑定记录 |
| `Services/AllocationService.cs` | 在事务中处理幂等重放、并发分配、已有绑定复用和游标推进 |
| `Persistence/` | 管理 EF Core 映射、数据库异常和 `Migrations/` 下的迁移 |
| `Security/`、`Health/` | 实现管理员密钥认证和 PostgreSQL 就绪检查 |
| `Pages/Admin/`、`Pages/Shared/`、`wwwroot/` | 管理后台、共享布局和离线 Bootstrap 5 资源 |
| `MacAllocator.Client/` | 供 WPF 等 .NET 应用使用的独立 HTTP 客户端。变更 API 契约时同步检查客户端模型和 `ClientTests` |
| `tests/MacAllocator.Tests/` | 存放 xUnit 单元测试、API 测试和 PostgreSQL 集成测试 |
| `Dockerfile`、`compose.yaml`、`deploy/` | 构建 Linux 镜像，编排服务，初始化密钥并验证部署 |

## 必须保持的业务规则

- **地址块**仅支持对齐的全局单播前缀 `/24`、`/28`、`/36`。管理员确认企业权属，服务校验格式和范围冲突。不同地址块不得重叠。
- **地址池**的起止地址均包含在池内，整个范围必须落在所属地址块内。池之间不得重叠，停用后仍占用原范围。创建后不得改变归属或边界，分配游标不得回退。
- **永久绑定**要求 MAC 和 `(DeviceSerial, InterfaceIndex)` 分别全局唯一。序列号去除首尾空白后区分大小写。不得修改、删除或回收已发放的绑定。
- **批量分配**按请求顺序为全新网口连续发号。申请、绑定、明细和游标在同一事务中提交，任何失败都应整体回滚。全部网口已绑定在所选池时可复用，不消耗容量。部分已绑定或存在跨池绑定时返回 `409`。
- **幂等重放**按认证身份和 `Idempotency-Key` 区分请求。相同键和相同规范化内容返回原成功结果，不新增申请。更换地址池、网口或网口顺序后沿用原键应返回 `409`。当前共享管理员密钥的调用方共用同一幂等键空间。

## 本地开发与验证

在仓库根目录使用 .NET 10 SDK 执行以下命令。数据库创建和本地密钥配置见 [README.md](README.md)。

```sh
dotnet restore MacAllocator.slnx
dotnet build MacAllocator.slnx
dotnet test tests/MacAllocator.Tests/MacAllocator.Tests.csproj
```

首次建表或有待应用的迁移时，先确认连接指向目标开发库，再执行迁移。普通 API 启动不会自动迁移。

```sh
dotnet run --launch-profile http -- --migrate-db
dotnet run --launch-profile http
```

HTTP 开发地址为 `http://localhost:5058`。使用 `dotnet run --launch-profile https` 可同时监听 `https://localhost:7077`。需要热重载时运行 `dotnet watch run --launch-profile http`。

- 修改接口时，用 `MacAllocator.http` 或 HTTP 客户端核对状态码、JSON 结构和错误码，并补充对应的自动化测试。
- 修改持久化或分配逻辑时，将 `MACALLOCATOR_TEST_CONNECTION` 指向专用 PostgreSQL 测试库，重新运行测试。测试会创建并清理临时 schema，禁止指向生产库。未配置连接时集成测试会跳过，报告结果时注明跳过情况。
- 涉及并发或事务时，重点验证同键重放、跨池竞争、容量耗尽和失败回滚，检查绑定记录与游标是否一致。

## 编码与数据库变更

- C# 使用四个空格缩进，花括号独占一行。类型和公共成员使用 PascalCase，参数和局部变量使用 camelCase。保留可空引用类型检查和隐式 using。
- 端点使用明确的名称，如 `AllocateMacAddresses`。业务逻辑放入领域类型或服务，错误响应沿用 Problem Details 和现有业务错误码。
- 数据库结构变更通过 EF Core 迁移交付。运行 `dotnet tool restore` 后，用 `dotnet ef migrations add <迁移名称> --output-dir Persistence/Migrations` 生成迁移并审查 SQL。保留 PostgreSQL 排斥约束、唯一约束、触发器和事务锁。不要用 `EnsureCreated` 替代迁移，以免漏装自定义约束和触发器。
- 新增应用源码目录时同步检查 `.dockerignore` 的允许列表，确保 Docker 构建包含所需文件。不要手工修改或提交 `bin/`、`obj/`、`.vs/`。

## 鉴权、部署与数据保护

- `/api/v1` 下的业务接口使用 `Administrator` 策略和 `X-Admin-Key` 请求头。管理员密钥至少 32 个字符。仅在 Development 环境提供 `/openapi/v1.json`。
- `/admin` 页面使用单独的管理员会话，登录页允许匿名访问。保留 Razor Pages 表单防伪校验，禁止用网页 Cookie 代替 API 密钥。后台与 API 复用业务校验和分配事务。
- 本地使用 .NET 用户机密或环境变量配置 `ConnectionStrings:MacAllocator` 和 `Authentication:AdminApiKey`。环境变量用双下划线替代冒号。容器从 `/run/secrets` 读取密钥。不得在代码、配置示例、请求文件或日志中写入真实凭据。
- Linux 和 WSL 部署步骤见 [部署指南](deploy/README.md)。Compose 默认仅监听 `127.0.0.1:15058`。用 `/health/ready` 确认数据库可连接且迁移已完成，`/health/live` 仅表示进程存活。修改容器配置后可在本地 PowerShell 7 运行 `./deploy/Smoke-Test.ps1`。
- 容器数据库与宿主机开发库相互独立。保留 `.secrets/` 和 PostgreSQL 数据卷，禁止用 `docker compose down -v` 清理业务环境。迁移或恢复后，先核对已发放的 MAC、分配历史和池游标，再恢复发号。

## 提交与合并请求

每次提交聚焦一项改动，使用简短的祈使句描述目的。合并请求应说明行为变化、关联问题、验证结果及配置或迁移要求。接口变更需同步更新文档，并附脱敏的请求和响应示例。
