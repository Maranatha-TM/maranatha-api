using System.Security.Claims;
using Maranatha.Api.Contracts;
using Maranatha.Api.Setup;
using Maranatha.Infrastructure;
using Maranatha.Infrastructure.Identity;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Maranatha.Api.Endpoints;

/// <summary>Signing up, the signed-in account, and accepting an invitation link.</summary>
public static class AccountEndpoints
{
    /// <summary>On the /auth group (rate-limited), beside Identity's /login and /refresh.</summary>
    public static RouteGroupBuilder MapSignup(this RouteGroupBuilder auth)
    {
        auth.MapPost("/signup", async Task<Results<NoContent, ValidationProblem>> (
            [FromBody] SignupRequest req, UserManager<AppUser> users, TimeProvider clock) =>
        {
            var v = new Validation();
            var email = v.Email("email", req.Email, required: true);
            var name = v.Text("displayName", req.DisplayName, Limits.Name, true, "Scrieți numele dvs.");
            if (string.IsNullOrEmpty(req.Password))
            {
                v.Add("password", "Alegeți o parolă.");
            }

            if (!v.IsValid)
            {
                return v.Problem();
            }

            var user = new AppUser
            {
                UserName = email,
                Email = email,
                // Nothing is sent yet, so nothing is confirmed; the account has no roles until an
                // administrator gives it some.
                EmailConfirmed = false,
                DisplayName = name,
                CreatedAt = clock.GetUtcNow(),
            };
            var created = await users.CreateAsync(user, req.Password!);
            return created.Succeeded ? TypedResults.NoContent() : Problems.Identity(created);
        })
            .WithSummary("Create your own account (no roles). Sign in with /auth/login afterwards.");

        return auth;
    }

    public static IEndpointRouteBuilder MapAccount(this IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/me").RequireAuthorization().WithTags("Account");

        me.MapGet("", async Task<Results<Ok<AccountInfo>, UnauthorizedHttpResult>> (
            ClaimsPrincipal principal, Access access, MaranathaDbContext db, CancellationToken ct) =>
            await access.ForAsync(principal, ct) is { } a
                ? TypedResults.Ok(await InfoAsync(db, a, ct))
                : TypedResults.Unauthorized())
            .WithSummary("The signed-in account: its roles, and what it may edit (the site shows edit buttons from this).");

        me.MapPatch("", async Task<Results<Ok<AccountInfo>, UnauthorizedHttpResult, ValidationProblem>> (
            [FromBody] UpdateAccountRequest req, ClaimsPrincipal principal, Access access, MaranathaDbContext db,
            CancellationToken ct) =>
        {
            if (await access.ForAsync(principal, ct) is not { } a)
            {
                return TypedResults.Unauthorized();
            }

            var v = new Validation();
            var name = v.Text("displayName", req.DisplayName, Limits.Name, true, "Scrieți numele dvs.");
            if (!v.IsValid)
            {
                return v.Problem();
            }

            await db.Users.Where(u => u.Id == a.UserId).ExecuteUpdateAsync(u => u.SetProperty(x => x.DisplayName, name), ct);
            return TypedResults.Ok(await InfoAsync(db, a, ct));
        })
            .WithSummary("Change your name. The password changes through /auth/manage/info.");

        var invites = app.MapGroup("/invites").RequireRateLimiting(RateLimitSetup.AuthPolicy).WithTags("Account");

        invites.MapGet("/{token}", async Task<Results<Ok<InviteInfo>, NotFound>> (
            string token, Invites links, MaranathaDbContext db, CancellationToken ct) =>
        {
            if (await links.FindOpenAsync(token, ct) is not { } invite)
            {
                return TypedResults.NotFound();
            }

            var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == invite.UserId, ct);
            return TypedResults.Ok(new InviteInfo(user.Email!, user.DisplayName));
        })
            .WithSummary("Whose account an invitation link is for. 404 when it is unknown, used, replaced or expired.");

        invites.MapPost("/{token}/accept", async Task<Results<NoContent, NotFound, ValidationProblem>> (
            string token, [FromBody] AcceptInviteRequest req, Invites links, UserManager<AppUser> users,
            MaranathaDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await links.FindOpenAsync(token, ct) is not { } invite
                || await users.FindByIdAsync(invite.UserId.ToString()) is not { } user)
            {
                return TypedResults.NotFound();
            }

            var v = new Validation();
            var name = v.Text("displayName", req.DisplayName, Limits.Name, false, "");
            if (string.IsNullOrEmpty(req.Password))
            {
                v.Add("password", "Alegeți o parolă.");
            }

            if (!v.IsValid)
            {
                return v.Problem();
            }

            // The link proves they received it, which is what an email confirmation would prove.
            var result = await users.HasPasswordAsync(user)
                ? await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), req.Password!)
                : await users.AddPasswordAsync(user, req.Password!);
            if (!result.Succeeded)
            {
                return Problems.Identity(result);
            }

            user.DisplayName = name ?? user.DisplayName;
            user.EmailConfirmed = true;
            Accounts.Check(await users.UpdateAsync(user));
            await Accounts.UnlockAsync(users, user);
            invite.UsedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return TypedResults.NoContent();
        })
            .WithSummary("Choose the password of an account created for you. Sign in with /auth/login afterwards.");

        return app;
    }

    public static async Task<AccountInfo> InfoAsync(MaranathaDbContext db, UserAccess access, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == access.UserId, ct);
        var roles = await Accounts.RolesOfAsync(db, [access.UserId], ct);
        var sections = await db.Sections.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);

        var grants = access.Grants
            .Select(g => g.SectionId is { } id && sections.TryGetValue(id, out var s)
                ? new AccountGrant(g.Permission, id, s.Slug, s.Name)
                : new AccountGrant(g.Permission, g.SectionId, null, null))
            .OrderBy(g => g.Permission).ThenBy(g => g.SectionName)
            .ToList();

        return new AccountInfo(user.Id, user.Email!, user.DisplayName, access.IsAdmin, user.HasTemporaryPassword,
            roles.GetValueOrDefault(user.Id, []), grants);
    }
}
