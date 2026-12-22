using System.Security.Claims;
using Maranatha.Infrastructure;
using Maranatha.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace Maranatha.Api.Setup;

/// <summary>A permission a role grants: on one section, or (null) on all of them.</summary>
public sealed record Grant(string Permission, int? SectionId);

/// <summary>What one account may do right now.</summary>
public sealed record UserAccess(Guid UserId, bool IsAdmin, IReadOnlyList<Grant> Grants)
{
    /// <summary>Administrators can do everything; everyone else what their roles grant.</summary>
    public bool Can(string permission, int? sectionId = null) =>
        IsAdmin || Grants.Any(g => g.Permission == permission && (g.SectionId is null || g.SectionId == sectionId));
}

/// <summary>
/// Reads an account's roles and permissions from the database, once per request. Never from the
/// bearer token: a token lives an hour, and taking a role away (or giving one) has to apply at
/// once, not when the token is next refreshed.
/// </summary>
public sealed class Access(MaranathaDbContext db)
{
    private UserAccess? _current;
    private bool _loaded;

    /// <summary>Null when nobody is signed in, or the account no longer exists.</summary>
    public async Task<UserAccess?> ForAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        if (_loaded)
        {
            return _current;
        }

        _loaded = true;
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            || !await db.Users.AnyAsync(u => u.Id == userId, ct))
        {
            return null;
        }

        var roleIds = db.UserRoles.Where(ur => ur.UserId == userId).Select(ur => ur.RoleId);
        var isAdmin = await db.Roles.AnyAsync(r => roleIds.Contains(r.Id) && r.Name == AppRoles.Admin, ct);
        var grants = await db.RolePermissions.Where(p => roleIds.Contains(p.RoleId))
            .Select(p => new Grant(p.Permission, p.SectionId))
            .Distinct()
            .ToListAsync(ct);

        return _current = new UserAccess(userId, isAdmin, grants);
    }

    public async Task<bool> CanAsync(ClaimsPrincipal principal, string permission, int? sectionId, CancellationToken ct = default) =>
        (await ForAsync(principal, ct))?.Can(permission, sectionId) == true;
}
