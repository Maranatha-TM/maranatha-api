using Maranatha.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMaranathaPersistence(builder.Configuration);
builder.Services.AddOpenApi();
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

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseForwardedHeaders();
app.UseCors();

app.MapGet("/", () => Results.Ok(new { service = "maranatha-api", status = "ok", health = "/health" }));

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
