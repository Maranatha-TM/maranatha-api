using System.Text.Json.Serialization;
using Maranatha.Api.Contracts;
using Maranatha.Api.Endpoints;
using Maranatha.Api.Setup;
using Maranatha.Infrastructure;
using Maranatha.Infrastructure.Identity;
using Microsoft.AspNetCore.HttpOverrides;

// `Maranatha.Api admins …` manages administrator accounts from the server and exits (Setup/AdminCommand.cs).
// Its words aren't configuration, so they are kept away from the builder.
var builder = WebApplication.CreateBuilder(AdminCommand.Matches(args) ? [] : args);

builder.Services.AddMaranathaPersistence(builder.Configuration);
builder.Services.AddMaranathaDataProtection(builder.Configuration);
builder.Services.AddMaranathaIdentity();
builder.Services.AddMaranathaOpenApi();
builder.Services.AddScoped<Invites>();

// Administrator accounts from the server, through the running API (Setup/AdminRequests.cs).
builder.Services.AddOptions<AdminRequestsOptions>().Bind(builder.Configuration.GetSection(AdminRequestsOptions.SectionName));
builder.Services.AddHostedService<AdminRequestService>();

// Enums travel as names ("Section"), both ways.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Injected rather than read inline, so tests control "now".
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHealthChecks().AddDbContextCheck<MaranathaDbContext>();

// Behind a reverse proxy on the same machine: trust only loopback, so a visitor can't
// spoof X-Forwarded-For.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    o.KnownProxies.Add(System.Net.IPAddress.Loopback);
    o.KnownProxies.Add(System.Net.IPAddress.IPv6Loopback);
});

// Exact origins, plus suffixes for the site's PR previews (Setup/CorsSetup.cs).
builder.Services.AddMaranathaCors(builder.Configuration);
builder.Services.AddMaranathaRateLimiting(builder.Configuration);

var app = builder.Build();

if (AdminCommand.Matches(args))
{
    // The web host is built but never started: no port, no background services.
    Environment.ExitCode = await AdminCommand.RunAsync(app.Services, args, Console.In, Console.Out);
    return;
}

// The contract with the site (openapi/v1.json) and its docs page; not on prod (Setup/OpenApiSetup.cs).
app.MapMaranathaOpenApi();

// Before the rate limiter, so per-IP partitions see the real client address.
app.UseForwardedHeaders();
app.UseCors(CorsSetup.PolicyName);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Identity's /register is replaced by /auth/signup (a name, Romanian messages); /forgotPassword and
// /resetPassword need email, which doesn't exist yet (an administrator resets a password meanwhile);
// and its two-factor endpoint is not offered: nothing uses it, and turned on from a stolen session (or by a stranger who
// signed up with someone's email) it would lock the owner out for good. The rest of /auth/manage
// (changing the password) checks the token's security stamp like every other signed-in route, so a
// session opened before a password reset can't use it. Middleware rather than an endpoint filter:
// body binding runs before a filter, and a malformed body would get a 400 that reveals the route.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (path.StartsWithSegments("/auth/register", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/auth/manage/2fa", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/auth/forgotPassword", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/auth/resetPassword", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    if (path.StartsWithSegments("/auth/manage", StringComparison.OrdinalIgnoreCase)
        && context.User.Identity?.IsAuthenticated == true
        && await context.RequestServices.GetRequiredService<Access>().ForAsync(context.User, context.RequestAborted) is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next(context);
});

// /auth: Identity's /login, /refresh, /manage/info (change password), and our /signup.
var auth = app.MapGroup("/auth").RequireRateLimiting(RateLimitSetup.AuthPolicy).WithTags("Auth");
auth.MapIdentityApi<AppUser>().Add(endpoint =>
{
    // Not offered (above): /register, /manage/2fa, and everything that needs email, which doesn't
    // exist yet: the confirmation links and the forgotten-password pair.
    string[] hidden = ["register", "confirmEmail", "resendConfirmationEmail", "2fa", "forgotPassword", "resetPassword"];
    if (endpoint is RouteEndpointBuilder { RoutePattern.RawText: { } route }
        && hidden.Any(h => route.EndsWith(h, StringComparison.Ordinal)))
    {
        endpoint.Metadata.Add(new ExcludeFromDescriptionAttribute());
    }
});
auth.MapSignup();

app.MapAccount();
app.MapSections();

// Administrators only, checked against the database on every request (Setup/Access.cs): a token
// lives an hour, and taking the role away has to apply at once.
var admin = app.MapGroup("/admin").RequireAuthorization();
admin.AddEndpointFilter(async (context, next) =>
{
    var access = await context.HttpContext.RequestServices.GetRequiredService<Access>()
        .ForAsync(context.HttpContext.User, context.HttpContext.RequestAborted);
    return access is null ? TypedResults.Unauthorized()
        : !access.IsAdmin ? TypedResults.Forbid()
        : await next(context);
});
admin.MapGroup("").WithTags("Admin: accounts").MapAdminUsers();
admin.MapGroup("").WithTags("Admin: roles").MapAdminRoles();
admin.MapGroup("").WithTags("Admin: sections").MapAdminSections();

app.MapGet("/", () => TypedResults.Ok(new ServiceInfo("maranatha-api", "ok", "/health")))
    .WithTags("Service")
    .WithSummary("What answers here, and where its health check is.")
    .DisableRateLimiting();

// Round-trips the database, so green means the API can actually serve.
app.MapHealthChecks("/health").DisableRateLimiting();

// Migrations run at startup, after copying a database that already holds data.
await using (var scope = app.Services.CreateAsyncScope())
{
    var backups = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath,
        app.Configuration["Database:BackupPath"] ?? "App_Data/backups"));
    await MaranathaDatabase.PrepareAsync(scope.ServiceProvider.GetRequiredService<MaranathaDbContext>(), backups);
}

// The Administrator role, and the first administrators from Bootstrap:Admins.
await StartupTasks.RunAsync(app.Services, app.Configuration, app.Logger);

app.Run();

/// <summary>Marker so the integration tests can host this app in-process.</summary>
public partial class Program;
