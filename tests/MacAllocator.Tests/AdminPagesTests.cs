using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MacAllocator.Tests;

public sealed class AdminPagesTests
{
    private static HttpClient Browser(ApiFactory factory) => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    private static async Task<string> TokenAsync(HttpClient client, string page)
    {
        var html = await client.GetStringAsync(page);
        var match = Regex.Match(html, """name="__RequestVerificationToken"[^>]*value="([^"]+)"[^>]*""");
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    private static async Task LoginAsync(HttpClient client)
    {
        var token = await TokenAsync(client, "/admin/login");
        using var result = await client.PostAsync("/admin/login", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["adminKey"] = ApiFactory.AdminKey, ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.Contains(result.Headers.GetValues("Set-Cookie"), cookie =>
            cookie.Contains("MacAllocator.Admin=") && cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase)
            && cookie.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/blocks")]
    [InlineData("/admin/pools")]
    [InlineData("/admin/allocate")]
    [InlineData("/admin/records")]
    [InlineData("/admin/activity")]
    [InlineData("/admin/settings")]
    public async Task AdminPages_RequireSessionEvenWithApiKey(string path)
    {
        await using var factory = new ApiFactory();
        using var client = Browser(factory);
        client.DefaultRequestHeaders.Add("X-Admin-Key", ApiFactory.AdminKey);
        using var result = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.Equal("/admin/login", result.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task Login_RejectsForgeryAndWrongKeyWithoutEchoingInput()
    {
        await using var factory = new ApiFactory();
        using var client = Browser(factory);
        using var forged = await client.PostAsync("/admin/login", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["adminKey"] = ApiFactory.AdminKey }));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);

        const string wrong = "incorrect-test-key-do-not-reflect";
        using var result = await client.PostAsync("/admin/login", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["adminKey"] = wrong, ["__RequestVerificationToken"] = await TokenAsync(client, "/admin/login")
            }));
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.DoesNotContain(wrong, await result.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task Session_DoesNotGrantApiAccessAndLogoutRequiresAntiforgery()
    {
        await using var factory = new ApiFactory();
        using var client = Browser(factory);
        await LoginAsync(client);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/mac-pools")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/admin/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/admin/allocate", null)).StatusCode);
        var token = await TokenAsync(client, "/admin/settings");
        using var logout = await client.PostAsync("/admin/logout", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin/settings")).StatusCode);
    }

    [PostgresFact]
    public async Task AdminWorkflow_PreviewsBeforeAllocatingAndReplaysWithoutConsumingCapacity()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var factory = new ApiFactory { ConnectionString = database.ConnectionString };
        using var client = Browser(factory);
        await LoginAsync(client);
        var token = await TokenAsync(client, "/admin");
        await using var db = database.CreateContext();

        async Task<HttpResponseMessage> SubmitAsync(string path, Dictionary<string, string> form)
        {
            form["__RequestVerificationToken"] = token;
            return await client.PostAsync("/admin/" + path, new FormUrlEncodedContent(form));
        }

        var blockForm = new Dictionary<string, string>
        {
            ["Input.Name"] = "Test Block", ["Input.Prefix"] = "00:11:22:00:00:00",
            ["Input.PrefixLength"] = "24", ["Input.RegistrationNumber"] = "TEST"
        };
        Assert.Equal(HttpStatusCode.Redirect, (await SubmitAsync("blocks", blockForm)).StatusCode);
        var conflict = await SubmitAsync("blocks", blockForm);
        Assert.Contains("重叠", WebUtility.HtmlDecode(await conflict.Content.ReadAsStringAsync()));
        var block = await db.AddressBlocks.SingleAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await SubmitAsync("pools", new()
        {
            ["Input.AddressBlockId"] = block.Id.ToString(), ["Input.Name"] = "Test Pool",
            ["Input.StartAddress"] = "00:11:22:00:00:00", ["Input.EndAddress"] = "00:11:22:00:00:0F",
            ["Input.IsEnabled"] = "true"
        })).StatusCode);
        var pool = await db.MacPools.AsNoTracking().SingleAsync();
        var allocation = new Dictionary<string, string>
        {
            ["PoolId"] = pool.Id.ToString(), ["Batch"] = Guid.NewGuid().ToString(),
            ["Devices"] = "AA,0\nAA,1", ["action"] = "preview"
        };
        using var preview = await SubmitAsync("allocate", allocation);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Empty(await db.MacAssignments.ToListAsync());
        allocation["action"] = "confirm";
        using var first = await SubmitAsync("allocate", allocation);
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        using var replay = await SubmitAsync("allocate", allocation);
        Assert.Equal(first.Headers.Location, replay.Headers.Location);
        Assert.Single(await db.AllocationRequests.ToListAsync());
        Assert.Equal(2, await db.MacAssignments.CountAsync());
        Assert.Equal(pool.StartValue + 2, (await db.MacPools.SingleAsync()).NextValue);
        Assert.Contains("00:11:22:00:00:01", await client.GetStringAsync(first.Headers.Location));
        Assert.Contains("12.5%", await client.GetStringAsync("/admin"));
        Assert.Contains("00:11:22:00:00:00", await client.GetStringAsync("/admin/records?query=AA"));
        Assert.Contains("Test Pool", await client.GetStringAsync("/admin/activity"));
    }
}
