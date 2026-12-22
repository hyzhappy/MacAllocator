using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace MacAllocator.Security;

public sealed class AdminKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IConfiguration configuration) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AdminKey";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Admin-Key", out var supplied) || supplied.Count != 1)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        if (!Matches(configuration, supplied[0]))
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid administrator credentials."));
        }

        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(Principal(SchemeName), SchemeName)));
    }

    internal static ClaimsPrincipal Principal(string scheme) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "administrator"), new Claim(ClaimTypes.Role, "Administrator")], scheme));

    internal static bool Matches(IConfiguration configuration, string? supplied)
    {
        var expected = configuration["Authentication:AdminApiKey"];
        return !string.IsNullOrWhiteSpace(expected) && expected.Length >= 32 && supplied is not null &&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
                SHA256.HashData(Encoding.UTF8.GetBytes(supplied)));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = SchemeName;
        await Results.Problem(statusCode: 401, title: "Administrator authentication required.")
            .ExecuteAsync(Context);
    }
}
