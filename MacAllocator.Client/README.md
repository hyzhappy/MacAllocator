# MacAllocator.Client

供 WPF 或其他 C# 程序调用 MacAllocator v1 API。目标框架为 .NET Standard 2.0，可用于 .NET Framework 4.7.2、4.8 和现代 .NET WPF。唯一直接的 NuGet 依赖是 Newtonsoft.Json 13.0.4，不依赖 Web 项目、EF Core、PostgreSQL 驱动或 WPF 控件。

## 添加引用

任选以下一种方式。

- 同一代码库中，在 Visual Studio 里把 `MacAllocator.Client.csproj` 添加为现有项目，然后给 WPF 项目添加对该类库的项目引用。
- 独立项目中，在仓库根目录运行下面的命令。把生成的 `artifacts/packages` 文件夹添加为 Visual Studio 的本地 NuGet 程序包源，选择“全部”源后安装 `MacAllocator.Client`。保留能提供 Newtonsoft.Json 的源，离线时把这个依赖的 nupkg 也放入本地源。

```powershell
dotnet pack MacAllocator.Client/MacAllocator.Client.csproj -c Release -o artifacts/packages
```

## 在 WPF 中接入

服务地址填写根路径，例如本机开发地址 `http://localhost:5058` 或本机容器地址 `http://127.0.0.1:15058`。不要追加 `/admin` 或 `/api/v1`。支持 IIS 子路径，例如 `https://example.test/macallocator/`。默认远程访问要求 HTTPS。

从 1.1.0 开始，受控测试环境可以按客户端实例显式开启远程 HTTP。两种构造方式任选一种。

```csharp
var client = new MacAllocatorClient("http://192.168.1.100:8088", key,
    allowInsecureHttp: true, timeout: TimeSpan.FromSeconds(30));

// 也可传入已配置 BaseAddress 并禁用自动重定向的 HttpClient
var injected = new MacAllocatorClient(httpClient, key, allowInsecureHttp: true);
```

**HTTP 会明文传输共享管理员密钥和设备信息。** 公网建议使用 HTTPS 或 SSH 隧道。该选项不影响其他客户端，不关闭 HTTPS 证书校验，也不会自动降级。启用 HTTPS 后将地址改为 `https://` 并移除该参数。

从受控配置或用户输入取得管理员密钥。以下示例使用进程环境变量 `MACALLOCATOR_ADMIN_KEY`。这是应用侧示例变量名，服务端仍使用原有的 `Authentication:AdminApiKey`。不要将密钥写进源码、安装包、日志或项目文件。

在已有窗口的 XAML 中加入控件，并将下方方法和字段放入该窗口的代码隐藏文件。也可把客户端注入 ViewModel。

```xml
<StackPanel>
    <Button Content="刷新地址池" Click="Refresh_Click" />
    <ComboBox x:Name="Pools" DisplayMemberPath="Name" SelectedValuePath="Id" />
    <TextBlock x:Name="Status" />
</StackPanel>
```

```csharp
using MacAllocator.Client;
using System;
using System.Net.Http;
using System.Threading;
using System.Windows;

// 放在窗口类中
private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
private MacAllocatorClient client;

private async void Refresh_Click(object sender, RoutedEventArgs e)
{
    var key = Environment.GetEnvironmentVariable("MACALLOCATOR_ADMIN_KEY");
    if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
    {
        Status.Text = "请配置管理员密钥。";
        return;
    }

    try
    {
        if (client == null)
            client = new MacAllocatorClient("http://localhost:5058", key);

        Pools.ItemsSource = await client.GetMacPoolsAsync(
            isEnabled: true, limit: 200, cancellationToken: lifetime.Token);
        Status.Text = "已加载首批启用的地址池。";
    }
    catch (MacAllocatorApiException ex)
    {
        Status.Text = $"服务返回 {(int)ex.StatusCode}，{ex.Code ?? ex.Message}";
    }
    catch (OperationCanceledException)
    {
        Status.Text = "请求超时或已取消。";
    }
    catch (HttpRequestException)
    {
        Status.Text = "无法连接到服务，请检查网络和服务器地址。";
    }
    catch (System.IO.InvalidDataException)
    {
        Status.Text = "服务响应格式异常。";
    }
}

protected override void OnClosed(EventArgs e)
{
    lifetime.Cancel();
    client?.Dispose();
    lifetime.Dispose();
    base.OnClosed(e);
}
```

在窗口或应用生命周期内复用客户端。不要在 UI 线程使用 `.Result` 或 `.Wait()`。如果使用 `new MacAllocatorClient(httpClient, key)`，需为传入的 HttpClient 设置 BaseAddress，禁用自动重定向，不要在默认请求头中设置管理员密钥。调用方负责释放传入的 HttpClient。

## 分配与查询

以下示例在异步方法中执行，`poolId` 来自所选地址池，`jobKey` 是当前工单批次的唯一幂等键。首次提交前生成并保存该键和有序网口列表，例如 `"wpf-" + Guid.NewGuid().ToString("N")`。同一次操作只调用单网口或批量重载之一。

```csharp
// 单网口
var result = await client.AllocateAsync(poolId, "SN0001", 0, jobKey, token);
var mac = result.Assignments[0].Mac;
var original = await client.GetAllocationAsync(result.AllocationId, token);
var owner = await client.GetAssignmentAsync(mac, token);
var bindings = await client.GetAssignmentsAsync("SN0001", poolId, cancellationToken: token);
```

```csharp
// 另一个业务批次，使用它自己的 batchKey
var interfaces = new[] { new DeviceInterface("SN0002", 0), new DeviceInterface("SN0002", 1) };
var batch = await client.AllocateAsync(poolId, interfaces, batchKey, token);
```

- 一次申请 1 至 1000 个网口，按传入顺序返回。全新网口分配连续地址，所有网口已在同池绑定时可复用。混合新旧网口或跨池冲突会整批拒绝。
- 请求超时、用户取消或响应丢失时，服务器可能已经提交。保留原地址池、网口内容、顺序和幂等键重试。类库不自动重试，不自动生成新键。相同管理员身份的多台设备共用键空间。
- `ReusedExisting` 表示该申请是否复用原绑定。同键重放仍返回原结果，不能用此字段判断是否重放。
- 分配为永久操作。生产环境不要使用示例序列号试发。当前密钥具有管理员权限，只应提供给受信任的管理终端。

## 方法速查

| 用途 | 方法 |
| --- | --- |
| 服务存活 / 数据库就绪 | `IsAliveAsync`、`IsReadyAsync`，健康检查不发送管理员密钥，不验证权限 |
| IEEE 地址块 | `GetAddressBlocksAsync`、`GetAddressBlockAsync`、`CreateAddressBlockAsync` |
| 地址池 | `GetMacPoolsAsync`、`GetMacPoolAsync`、`CreateMacPoolAsync`、`UpdateMacPoolAsync` |
| 永久分配及申请查询 | `AllocateAsync`、`GetAllocationAsync` |
| 查询绑定 | `GetAssignmentsAsync`、`GetAssignmentAsync` |

列表默认每页 50 条，`limit` 范围为 1 至 200，下一页设置 `offset` 为已读取条数。只停用池时传入 `new UpdateMacPoolRequest { IsEnabled = false }`。省略备注保留原值，显式设置 `Notes = null` 清空备注。

服务器拒绝业务请求时抛出 `MacAllocatorApiException`，可读取 `StatusCode`、`Code`、`Detail`、`TraceId` 和字段错误 `Errors`。例如 401 表示认证失败，409 可按 `mac_pool_exhausted`、`mac_pool_disabled`、`idempotency_key_conflict` 等错误码提示用户。健康检查遇到 503 返回 false。网络错误、超时和取消仍使用 .NET 原生异常。
