using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Maranatha.Infrastructure;

/// <summary>
/// Stores a <see cref="DateTimeOffset"/> as fixed-width UTC text ("2026-12-21 18:51:19.0000000").
///
/// SQLite has no date type. EF's default text for DateTimeOffset varies in width and keeps
/// the offset, so EF refuses to compare or sort it in SQL. Fixed width and always UTC makes
/// text order the same as time order, so <c>ExpiresAt &gt; now</c> and newest-first lists run in
/// the database, and a person reading the table still sees a date.
/// </summary>
public sealed class UtcTextConverter() : ValueConverter<DateTimeOffset, string>(
    v => UtcText.Write(v),
    v => UtcText.Read(v));

public static class UtcText
{
    private const string Format = "yyyy-MM-dd HH:mm:ss.fffffff";

    public static string Write(DateTimeOffset value) =>
        value.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);

    public static DateTimeOffset Read(string value) =>
        new(DateTime.SpecifyKind(DateTime.ParseExact(value, Format, CultureInfo.InvariantCulture), DateTimeKind.Utc));
}

/// <summary>
/// Case-insensitive search that also covers Romanian letters.
///
/// SQLite's LIKE ignores case for a–z only, so "ștefan" would miss "Ștefan". Both sides are
/// lowered in .NET instead (<see cref="Fold"/>, registered on every connection as
/// <c>maranatha_fold</c>), then compared with LIKE. Same matches as Postgres ILIKE had.
/// </summary>
public static class SearchText
{
    public const string FunctionName = "maranatha_fold";

    /// <summary>Lowercases a column in SQL. Usable only inside a query.</summary>
    public static string Fold(string value) => Lower(value)!;

    /// <summary>A LIKE pattern that finds <paramref name="query"/> anywhere, already folded.</summary>
    public static string Contains(string query) => $"%{Lower(query.Trim())}%";

    internal static string? Lower(string? value) => value?.ToLowerInvariant();
}

/// <summary>Registers <see cref="SearchText.FunctionName"/> on each connection EF opens.</summary>
internal sealed class SqliteFunctionsInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        Register(connection);

    public override Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Register(connection);
        return Task.CompletedTask;
    }

    private static void Register(DbConnection connection)
    {
        if (connection is SqliteConnection sqlite)
        {
            sqlite.CreateFunction<string?, string?>(SearchText.FunctionName, SearchText.Lower, isDeterministic: true);
        }
    }
}

/// <summary>Opening the database: migrations, journal mode and copies of the file.</summary>
public static class MaranathaDatabase
{
    /// <summary>
    /// Applies pending migrations, first copying the database aside when it already holds
    /// data, so a migration that goes wrong can be undone by putting the copy back.
    /// Then switches the file to WAL, so the readers of a page never wait for a write.
    /// </summary>
    public static async Task PrepareAsync(MaranathaDbContext db, string backupDirectory, CancellationToken ct = default)
    {
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();

        if (pending.Count > 0 && applied.Count > 0)
        {
            await BackupAsync(db, backupDirectory, $"before-{pending[0]}", ct);
        }

        if (pending.Count > 0)
        {
            await db.Database.MigrateAsync(ct);
        }

        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
    }

    /// <summary>
    /// A consistent copy of the live database (<c>VACUUM INTO</c>): safe while the API is
    /// writing, unlike copying the file. Returns the copy's path.
    /// </summary>
    public static async Task<string> BackupAsync(MaranathaDbContext db, string directory, string label, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.GetFullPath(Path.Combine(directory, $"maranatha-{stamp}-{label}.db"));

        // VACUUM INTO takes any expression for the file name, so the path is a parameter.
        await db.Database.ExecuteSqlAsync($"VACUUM INTO {path}", ct);
        return path;
    }
}
