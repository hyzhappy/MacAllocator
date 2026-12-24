using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace MacAllocator.Client;

/// <summary>可在多个窗口之间复用的 MacAllocator v1 客户端。</summary>
public sealed class MacAllocatorClient : IDisposable
{
    private static readonly JsonSerializerSettings JsonSettings = new()
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        DateParseHandling = DateParseHandling.None,
        CheckAdditionalContent = true
    };
    private readonly HttpClient http;
    private readonly Uri root;
    private readonly string adminKey;
    private readonly bool ownsHttpClient;
    private bool disposed;

    /// <summary>默认仅回环地址允许 HTTP。</summary>
    public MacAllocatorClient(string serverUrl, string adminKey, TimeSpan? timeout = null)
        : this(serverUrl, adminKey, allowInsecureHttp: false, timeout: timeout)
    {
    }

    /// <summary>显式开启 allowInsecureHttp 后，此实例允许远程 HTTP，密钥和业务数据将明文传输。</summary>
    public MacAllocatorClient(string serverUrl, string adminKey, bool allowInsecureHttp, TimeSpan? timeout = null)
    {
        root = ValidateRoot(new Uri(serverUrl, UriKind.Absolute), allowInsecureHttp);
        this.adminKey = ValidateKey(adminKey);
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(30)
        };
        ownsHttpClient = true;
    }

    /// <summary>使用调用方提供的 HttpClient。请设置 BaseAddress 并禁用自动重定向。由调用方释放 HttpClient。</summary>
    public MacAllocatorClient(HttpClient httpClient, string adminKey)
        : this(httpClient, adminKey, allowInsecureHttp: false)
    {
    }

    /// <summary>调用方应禁用自动重定向。开启远程 HTTP 会明文传输密钥和业务数据。</summary>
    public MacAllocatorClient(HttpClient httpClient, string adminKey, bool allowInsecureHttp)
    {
        http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        root = ValidateRoot(http.BaseAddress, allowInsecureHttp);
        this.adminKey = ValidateKey(adminKey);
    }

    public Task<bool> IsAliveAsync(CancellationToken cancellationToken = default) =>
        CheckHealthAsync("health/live", cancellationToken);

    public Task<bool> IsReadyAsync(CancellationToken cancellationToken = default) =>
        CheckHealthAsync("health/ready", cancellationToken);

    public Task<IReadOnlyList<AddressBlock>> GetAddressBlocksAsync(
        int offset = 0, int limit = 50, CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<AddressBlock>>(HttpMethod.Get, "address-blocks" + Page(offset, limit), cancellationToken);

    public Task<AddressBlock> GetAddressBlockAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<AddressBlock>(HttpMethod.Get, $"address-blocks/{id:D}", cancellationToken);

    public Task<AddressBlock> CreateAddressBlockAsync(
        CreateAddressBlockRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<AddressBlock>(HttpMethod.Post, "address-blocks", cancellationToken,
            request ?? throw new ArgumentNullException(nameof(request)));

    public Task<IReadOnlyList<MacPool>> GetMacPoolsAsync(Guid? addressBlockId = null, bool? isEnabled = null,
        int offset = 0, int limit = 50, CancellationToken cancellationToken = default)
    {
        var path = "mac-pools" + Page(offset, limit);
        if (addressBlockId.HasValue)
        {
            path += $"&addressBlockId={addressBlockId:D}";
        }
        if (isEnabled.HasValue)
        {
            path += isEnabled.Value ? "&isEnabled=true" : "&isEnabled=false";
        }
        return SendAsync<IReadOnlyList<MacPool>>(HttpMethod.Get, path, cancellationToken);
    }

    public Task<MacPool> GetMacPoolAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<MacPool>(HttpMethod.Get, $"mac-pools/{id:D}", cancellationToken);

    public Task<MacPool> CreateMacPoolAsync(CreateMacPoolRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<MacPool>(HttpMethod.Post, "mac-pools", cancellationToken,
            request ?? throw new ArgumentNullException(nameof(request)));

    public Task<MacPool> UpdateMacPoolAsync(Guid id, UpdateMacPoolRequest request,
        CancellationToken cancellationToken = default)
    {
        var fields = (request ?? throw new ArgumentNullException(nameof(request))).ToPatch();
        if (fields.Count == 0)
        {
            throw new ArgumentException("请至少指定一个要修改的字段。", nameof(request));
        }
        return SendAsync<MacPool>(new HttpMethod("PATCH"), $"mac-pools/{id:D}", cancellationToken, fields);
    }

    /// <summary>永久分配一个网口。重试时应使用相同的幂等键及参数。</summary>
    public Task<Allocation> AllocateAsync(Guid poolId, string deviceSerial, int interfaceIndex,
        string idempotencyKey, CancellationToken cancellationToken = default) =>
        AllocateAsync(poolId, new[] { new DeviceInterface(deviceSerial, interfaceIndex) },
            idempotencyKey, cancellationToken);

    /// <summary>按网口顺序永久分配。同一批次重试时不得更换幂等键或调整网口顺序。</summary>
    public Task<Allocation> AllocateAsync(Guid poolId, IReadOnlyList<DeviceInterface> interfaces,
        string idempotencyKey, CancellationToken cancellationToken = default)
    {
        if (interfaces == null || interfaces.Count is < 1 or > 1000)
        {
            throw new ArgumentException("每批应包含 1 至 1000 个网口。", nameof(interfaces));
        }
        if (string.IsNullOrEmpty(idempotencyKey) || idempotencyKey.Length > 128 ||
            idempotencyKey.Any(c => c is < '!' or > '~'))
        {
            throw new ArgumentException("幂等键应为 1 至 128 个不含空格的可打印 ASCII 字符。", nameof(idempotencyKey));
        }
        return SendAsync<Allocation>(HttpMethod.Post, "allocations", cancellationToken,
            new { poolId, interfaces }, idempotencyKey);
    }

    public Task<Allocation> GetAllocationAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<Allocation>(HttpMethod.Get, $"allocations/{id:D}", cancellationToken);

    public Task<IReadOnlyList<MacAssignment>> GetAssignmentsAsync(string? deviceSerial = null, Guid? poolId = null,
        int offset = 0, int limit = 50, CancellationToken cancellationToken = default)
    {
        var path = "assignments" + Page(offset, limit);
        if (deviceSerial != null)
        {
            path += "&deviceSerial=" + Uri.EscapeDataString(deviceSerial);
        }
        if (poolId.HasValue)
        {
            path += $"&poolId={poolId:D}";
        }
        return SendAsync<IReadOnlyList<MacAssignment>>(HttpMethod.Get, path, cancellationToken);
    }

    public Task<MacAssignment> GetAssignmentAsync(string mac, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mac) || mac.Any(c => !Uri.IsHexDigit(c) && c != ':' && c != '-'))
        {
            throw new ArgumentException("请提供完整的 MAC 地址。", nameof(mac));
        }
        return SendAsync<MacAssignment>(HttpMethod.Get, "assignments/" + mac, cancellationToken);
    }

    private async Task<bool> CheckHealthAsync(string path, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        using var response = await http.GetAsync(new Uri(root, path), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return false;
        }
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return path == "health/ready"
            ? body.Trim() == "Healthy"
            : Deserialize<Dictionary<string, string>>(body)?.TryGetValue("status", out var status) == true && status == "ok";
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, CancellationToken cancellationToken,
        object? body = null, string? idempotencyKey = null) where T : class
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(method, new Uri(root, "api/v1/" + path));
        request.Headers.Add("X-Admin-Key", adminKey);
        if (idempotencyKey != null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }
        if (body != null)
        {
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            JsonSerializer.Create(JsonSettings).Serialize(writer, body);
            request.Content = new StringContent(writer.ToString(), Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Deserialize<T>(json) ?? throw new InvalidDataException("服务器返回了空结果。");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("服务器响应不符合 MacAllocator API 格式。", exception);
        }
    }

    private static T? Deserialize<T>(string json) where T : class
    {
        using var reader = new StringReader(json);
        return JsonSerializer.Create(JsonSettings).Deserialize<T>(new JsonTextReader(reader));
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        ApiProblem? problem = null;
        if (response.Content != null)
        {
            try
            {
                problem = Deserialize<ApiProblem>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
            catch (JsonException)
            {
                // Reverse proxies may send plain text or HTML. Preserve the HTTP status without exposing the body.
            }
        }
        throw new MacAllocatorApiException(response.StatusCode, problem);
    }

    private static string Page(int offset, int limit) =>
        FormattableString.Invariant($"?offset={offset}&limit={limit}");

    private static Uri ValidateRoot(Uri? address, bool allowInsecureHttp)
    {
        if (address == null || !address.IsAbsoluteUri ||
            (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp) ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
        {
            throw new ArgumentException("请设置不含凭据、查询参数或片段的 HTTP 或 HTTPS 服务根地址。", nameof(address));
        }
        if (address.Scheme == Uri.UriSchemeHttp && !address.IsLoopback && !allowInsecureHttp)
        {
            throw new ArgumentException("默认禁止远程 HTTP，请使用 HTTPS 或显式设置 allowInsecureHttp: true。", nameof(address));
        }
        return new Uri(address.AbsoluteUri.TrimEnd('/') + "/");
    }

    private static string ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32 || key.Any(char.IsControl))
        {
            throw new ArgumentException("管理员密钥至少需要 32 个字符，不能包含控制字符。", nameof(key));
        }
        return key;
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(MacAllocatorClient));
        }
    }

    public void Dispose()
    {
        if (ownsHttpClient)
        {
            http.Dispose();
        }
        disposed = true;
    }
}
