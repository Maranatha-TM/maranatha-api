using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Maranatha.Api.Tests;

/// <summary>
/// Hosts the real app on a real SQLite file in the temp folder, one per test class. Starts with one
/// administrator from Bootstrap:Admins, as the servers do.
/// </summary>
public sealed class MaranathaAppFactory : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@maranatha.test";
    public const string AdminPassword = "admin-password";

    /// <summary>The API's JSON: camelCase, enums as names.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maranatha-test", Guid.NewGuid().ToString("N"));

    /// <summary>False: start with no administrator (the bootstrap tests).</summary>
    public bool WithBootstrapAdmin { get; init; } = true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Sqlite", $"Data Source={Path.Combine(_dir, "maranatha.db")}");
        builder.UseSetting("Database:BackupPath", Path.Combine(_dir, "backups"));
        builder.UseSetting("Cors:Origins:0", "https://maranathatm.ro");
        builder.UseSetting("Cors:OriginSuffixes:0", ".maranatha-web.pages.dev");
        builder.UseSetting("Site:Url", "https://site.test");
        if (WithBootstrapAdmin)
        {
            builder.UseSetting("Bootstrap:Admins:0:Email", AdminEmail);
            builder.UseSetting("Bootstrap:Admins:0:Password", AdminPassword);
            builder.UseSetting("Bootstrap:Admins:0:DisplayName", "Sebastian");
        }
        builder.UseSetting("RateLimits:GlobalPermitsPerMinute", "1000000");
        builder.UseSetting("RateLimits:AuthPermitsPerMinute", "1000000");
    }

    /// <summary>A client signed in as this account (a bearer token from /auth/login).</summary>
    public async Task<HttpClient> SignInAsync(string email, string password)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/auth/login", new { email, password });
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public Task<HttpClient> AdminAsync() => SignInAsync(AdminEmail, AdminPassword);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
