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
| `DataProtection:KeyPath` | folder for the keys that protect sign-in tokens; without it every restart signs everyone out |
| `Site:Url` | the site's address, for invitation links (`{Site:Url}/cont/activare?token=…`) |
| `Bootstrap:Admins` | `Email`, `Password`, `DisplayName` per entry: the first administrators (below) |
| `RateLimits:GlobalPermitsPerMinute`, `RateLimits:AuthPermitsPerMinute` | per-IP limits: everything (600), sign-in and invitations (20) |

## Accounts, roles and permissions

- **Accounts.** Anyone can sign up (`POST /auth/signup`): the account has no roles. An administrator
  can also create one with its roles already set (`POST /admin/users`): with a **temporary password**
  (they sign in at once; `/me` says `mustChangePassword` until they choose their own, by any route),
  or without one, and the answer carries an **invitation link** (`{Site:Url}/cont/activare?token=…`,
  7 days, one use, a new link ends the old) for them to choose it. Nothing is emailed yet: the admin
  sends the link. Sign-in is Identity's bearer tokens (`/auth/login`, `/auth/refresh`,
  `/auth/manage/info` to change the password; not the email, which needs confirmation by email).
  `/auth/register` is replaced by `/auth/signup`; `/auth/forgotPassword` and `/auth/resetPassword`
  answer 404 until there is email: an administrator resets a forgotten password (a temporary one, or
  a new link).
- **From the server** (anyone with SSH to the Plesk user, nobody else): `echo '<password>' | ssh plesk-maranatha
  /maranatha-api/bin/maranatha-admin <prod|stage> add <email> [name]` creates the account or takes the
  existing one, makes it an administrator and writes the password as given: the site's 6-character rule
  doesn't apply, so someone keeps a short password they like. `… list` shows the administrators. It
  applies at once (the running API does it: `Setup/AdminRequests.cs`) and ends the account's earlier
  sessions and links.
- **Administrator** is the built-in role: it can do everything, including managing accounts and
  roles. The first administrators come from `Bootstrap:Admins` in the server's `api.env`, and only
  while there is **no administrator at all**: created with that password if missing; an existing
  account gets the role only if its email is verified (never a sign-up: anyone could have signed up
  with that address first). After that, administrators are made in the admin, and a restart changes
  nothing. Nobody removes their own administrator role or account, and the last administrator can't
  be removed.
- **Roles** are made by administrators: a name, a description, and a set of permissions; a role
  with none is a label (Membru, Prezbiter). An account can have several.
- **Permissions** are a catalog in code (`Maranatha.Domain/Permissions.cs`), because each is enforced
  by the endpoints that check it. A section-scoped one is granted on one section, or (`sectionId`
  null) on all of them. `GET /admin/permissions` lists the catalog for the role editor; `GET /me`
  tells the site what the signed-in account may edit.
- **Checked on every request** against the database (`Setup/Access.cs`), never from the token: giving
  or taking a role or a permission applies at once, and a deleted account is signed out at once.
- **A password change ends every session opened before it** (the token's security stamp must still be
  the account's), whether they changed it or an administrator reset it: the site signs in again with
  the new password. It also ends any open invitation link. Two-factor sign-in isn't offered
  (`/auth/manage/2fa` answers 404).
- **Sections** are the pages permissions apply to now (a department, the pastor, the committee):
  anyone reads them, `section.edit` edits one's page (HTML kept to safe tags, `Setup/Html.cs`),
  administrators create, rename, order and delete them.

To add a permission: add it to the catalog, enforce it in its endpoint with
`access.CanAsync(principal, Permissions.X, sectionId)`, and test both the yes and the no.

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
