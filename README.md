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
and migrated on the first start. `GET /health` round-trips it. The API's docs are at `/docs`
(locally and on stage: https://api-stage.maranathatm.ro/docs), its OpenAPI document at
`/openapi/v1.json`.

## Configuration

| Key | Meaning |
|---|---|
| `ConnectionStrings:Sqlite` | required, e.g. `Data Source=/path/maranatha.db` |
| `Database:BackupPath` | where a copy of the database goes before each migration (default `App_Data/backups`) |
| `Cors:Origins`, `Cors:OriginSuffixes` | browser origins allowed to call the API: exact, and by host suffix (the site's PR previews, `.maranatha-web.pages.dev`) |
| `OpenApi:Public` | `true` serves `/openapi/v1.json` and `/docs` outside Development (stage sets it; prod doesn't) |

## The contract with the site

[`openapi/v1.json`](openapi/v1.json) is the API's OpenAPI document, committed. `maranatha-web`
generates its TypeScript types and client from it (`bun run api:types` there), so it is the one
description of every endpoint, parameter and response the site relies on.

- **It is kept current by the tests.** `OpenApiContractTests` compares it with what the API serves;
  when they differ it rewrites the file and fails. Change an endpoint, run `dotnet test`, commit the
  new `openapi/v1.json`: the PR's diff then shows the contract change. CI fails a PR that forgot.
- **Every endpoint says what it returns.** Use `TypedResults` (`Results<Ok<T>, NotFound>` as the
  lambda's return type when there is more than one outcome), never an untyped `Results.Ok(...)`:
  a test refuses an endpoint whose success response has no schema.
- Non-nullable properties are `required` in the schema and nullable ones allow `null`
  (`Setup/OpenApiSetup.cs`), so the site's types match what the JSON really carries.
- Give every endpoint a `.WithTags("…")` for its area (on its group when there is one) and a
  `.WithSummary("…")`: `/docs` groups by the tags and shows the summaries.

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
