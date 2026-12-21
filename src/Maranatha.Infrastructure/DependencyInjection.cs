using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Maranatha.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddMaranathaPersistence(
        this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Sqlite");

        // Empty, not just missing: appsettings.json ships "" as a placeholder, and an
        // empty string would otherwise open a throwaway in-memory database.
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:Sqlite is not configured. See README.md.");
        }

        // SQLite creates the file but not its folder.
        var file = new SqliteConnectionStringBuilder(connectionString).DataSource;
        if (!string.IsNullOrEmpty(file) && file != ":memory:" && Path.GetDirectoryName(Path.GetFullPath(file)) is { } dir)
        {
            Directory.CreateDirectory(dir);
        }

        services.AddDbContext<MaranathaDbContext>(options => options
            .UseSqlite(connectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new SqliteFunctionsInterceptor()));

        return services;
    }
}
