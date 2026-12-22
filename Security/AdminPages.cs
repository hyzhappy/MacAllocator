using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;

namespace MacAllocator.Security;

internal static class AdminPages
{
    public const string Scheme = "AdminSession";

    public static string KeyVersion(IConfiguration configuration) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configuration["Authentication:AdminApiKey"] ?? "")));

    public static void AddAdminPages(this IServiceCollection services)
    {
        // Compose has a read-only root filesystem. Session keys expire with this container.
        if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true")
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }

        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, AdminKeyAuthenticationHandler>(
                AdminKeyAuthenticationHandler.SchemeName, _ => { })
            .AddCookie(Scheme, options =>
            {
                options.LoginPath = "/admin/login";
                options.Cookie.Name = "MacAllocator.Admin";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
                options.SlidingExpiration = false;
                options.Events.OnValidatePrincipal = context =>
                {
                    var config = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
                    if (context.Principal?.FindFirst("version")?.Value != KeyVersion(config))
                    {
                        context.RejectPrincipal();
                    }
                    return Task.CompletedTask;
                };
            });
        services.AddAuthorization(options =>
        {
            options.AddPolicy("Administrator", policy => policy
                .AddAuthenticationSchemes(AdminKeyAuthenticationHandler.SchemeName)
                .RequireAuthenticatedUser().RequireRole("Administrator"));
            options.AddPolicy(Scheme, policy => policy.AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser().RequireRole("Administrator"));
        });
        services.AddRazorPages(options =>
        {
            options.Conventions.AuthorizeFolder("/Admin", Scheme);
            options.Conventions.AllowAnonymousToPage("/Admin/Login");
        }).AddViewOptions(options => options.HtmlHelperOptions.ClientValidationEnabled = false);
        services.AddRouting(options => options.LowercaseUrls = true);
    }

    public static void UseAdminHeaders(this WebApplication app)
    {
        app.UseWhen(context => context.Request.Path.StartsWithSegments("/admin"), branch =>
            branch.Use(async (context, next) =>
            {
                context.Response.Headers.CacheControl = "no-cache, no-store";
                context.Response.Headers.Pragma = "no-cache";
                context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; " +
                    "frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                await next();
            }));
    }
}
