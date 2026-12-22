using System.Security.Claims;
using Maranatha.Api.Contracts;
using Maranatha.Infrastructure;
using Maranatha.Infrastructure.Identity;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Maranatha.Api.Endpoints;

public static class CurrentUser
{
    /// <summary>
    /// The signed-in account's id. Throws rather than returning null: every call site sits behind
    /// RequireAuthorization, so a missing subject is a pipeline bug.
    /// </summary>
    public static Guid UserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : throw new InvalidOperationException("Authenticated principal carries no usable subject claim.");
}

internal static class Problems
{
    /// <summary>One field's error, in the shape the site puts under that field.</summary>
    public static ValidationProblem Field(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>Identity's refusals (a weak password, a taken email), in Romanian, under their fields.</summary>
    public static ValidationProblem Identity(IdentityResult result)
    {
        var errors = new Dictionary<string, string[]>();
        foreach (var e in result.Errors)
        {
            var field = e.Code.Contains("Email", StringComparison.Ordinal) || e.Code.Contains("UserName", StringComparison.Ordinal)
                ? "email"
                : "password";
            var message = Setup.IdentitySetup.PasswordMessage(e.Code, e.Description);
            errors[field] = errors.TryGetValue(field, out var list) ? [.. list, message] : [message];
        }
        return TypedResults.ValidationProblem(errors);
    }
}

internal static class Accounts
{
    /// <summary>
    /// For Identity calls that only fail on a bug or a race (the row changed underneath: a
    /// concurrency failure). Throwing makes it a 500, so an endpoint never answers success for a
    /// change that didn't happen.
    /// </summary>
    public static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity refused: " + string.Join("; ", result.Errors.Select(e => $"{e.Code}: {e.Description}")));
        }
    }

    /// <summary>
    /// After an administrator's reset or an accepted link: lifts a lockout from wrong attempts and
    /// turns two-factor sign-in off, so the new password alone signs in. (Two-factor isn't offered;
    /// this keeps it that way whatever an earlier session did.)
    /// </summary>
    public static async Task UnlockAsync(UserManager<AppUser> users, AppUser user)
    {
        Check(await users.SetLockoutEndDateAsync(user, null));
        Check(await users.ResetAccessFailedCountAsync(user));
        if (await users.GetTwoFactorEnabledAsync(user))
        {
            Check(await users.SetTwoFactorEnabledAsync(user, false));
        }
    }

    /// <summary>Each account's roles, Administrator first, then by name.</summary>
    public static async Task<Dictionary<Guid, IReadOnlyList<RoleRef>>> RolesOfAsync(
        MaranathaDbContext db, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var rows = await db.UserRoles.Where(ur => userIds.Contains(ur.UserId))
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Id, r.Name, r.IsSystem })
            .ToListAsync(ct);

        return rows.GroupBy(r => r.UserId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<RoleRef>)g.OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
                .Select(r => new RoleRef(r.Id, r.Name!)).ToList());
    }

    public static Task<int> AdminCountAsync(MaranathaDbContext db, CancellationToken ct) =>
        db.UserRoles.Join(db.Roles.Where(r => r.Name == AppRoles.Admin), ur => ur.RoleId, r => r.Id, (ur, _) => ur.UserId)
            .CountAsync(ct);
}
