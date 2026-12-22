using Maranatha.Api.Contracts;
using Maranatha.Api.Setup;
using Maranatha.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMaranathaPersistence(builder.Configuration);
builder.Services.AddMaranathaOpenApi();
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

var app = builder.Build();

// The contract with the site (openapi/v1.json) and its docs page; not on prod (Setup/OpenApiSetup.cs).
app.MapMaranathaOpenApi();

app.UseForwardedHeaders();
app.UseCors(CorsSetup.PolicyName);

app.MapGet("/", () => TypedResults.Ok(new ServiceInfo("maranatha-api", "ok", "/health")))
    .WithTags("Service")
    .WithSummary("What answers here, and where its health check is.");

// Round-trips the database, so green means the API can actually serve.
app.MapHealthChecks("/health");

// Migrations run at startup, after copying a database that already holds data.
await using (var scope = app.Services.CreateAsyncScope())
{
    var backups = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath,
        app.Configuration["Database:BackupPath"] ?? "App_Data/backups"));
    await MaranathaDatabase.PrepareAsync(scope.ServiceProvider.GetRequiredService<MaranathaDbContext>(), backups);
}

app.Run();

/// <summary>Marker so the integration tests can host this app in-process.</summary>
public partial class Program;
