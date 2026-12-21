# maranatha-api

API for the website of **Biserica Adventistă de Ziua a Șaptea Maranatha Timișoara**
(maranathatm.ro). A fresh start: the new site is designed from what the current WordPress site
offers, then built here and in [`maranatha-web`](https://github.com/Maranatha-TM/maranatha-web).

- **Stack:** .NET 10 (ASP.NET Core minimal APIs) · SQLite · EF Core 10 · xUnit
- **Hosting:** the Adventist conference's Plesk server, in the church's subscription, stage and
  prod. Merge to `main` deploys stage (https://api-stage.maranathatm.ro); a GitHub Release `vX.Y.Z`
  deploys prod (https://api.maranathatm.ro). How it works and how to operate it:
  [deploy/plesk/README.md](deploy/plesk/README.md).

## Running it

```bash
dotnet run --project src/Maranatha.Api   # http://localhost:5282
```

The database is a SQLite file, `src/Maranatha.Api/App_Data/maranatha.db` in Development, created
and migrated on the first start. `GET /health` round-trips it; OpenAPI is at `/openapi/v1.json`
in Development.

## Configuration

| Key | Meaning |
|---|---|
| `ConnectionStrings:Sqlite` | required, e.g. `Data Source=/path/maranatha.db` |
| `Database:BackupPath` | where a copy of the database goes before each migration (default `App_Data/backups`) |
| `Cors:Origins`, `Cors:OriginSuffixes` | browser origins allowed to call the API: exact, and by host suffix (the site's PR previews, `.maranatha-web.pages.dev`) |

## Database

Code-first EF Core migrations, applied at startup after copying a database that already holds
data. Change an entity, then:

```bash
dotnet tool restore
dotnet dotnet-ef migrations add <Name> -p src/Maranatha.Infrastructure -s src/Maranatha.Api
```

SQLite has no date type: every `DateTimeOffset` is stored as fixed-width UTC text
(`UtcTextConverter`), so comparisons and ordering run in SQL. For case-insensitive search use
`EF.Functions.Like(SearchText.Fold(column), SearchText.Contains(query))`: SQLite's `LIKE` folds
only a–z, and Romanian letters need the fold. (Both carried over from Speranța.)

## Tests

```bash
dotnet test
```

They host the real app on a real SQLite file in the temp folder.

## Layout

```
src/Maranatha.Domain          entities and enums. No EF, no web.
src/Maranatha.Infrastructure  DbContext, migrations, SQLite helpers.
src/Maranatha.Api             host and endpoints.
tests/Maranatha.Api.Tests     integration tests.
deploy/plesk                 the launcher, deploy scripts and how the server is set up.
```
