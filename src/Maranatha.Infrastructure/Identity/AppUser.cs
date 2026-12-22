using Maranatha.Domain.Entities;
using Microsoft.AspNetCore.Identity;

namespace Maranatha.Infrastructure.Identity;

/// <summary>
/// An account. People sign up themselves (an account with no roles), or an administrator
/// creates one with its roles already set: with an invitation link to choose a password, or
/// with a temporary password. What it may do comes from its roles.
/// </summary>
public class AppUser : IdentityUser<Guid>
{
    /// <summary>The name shown on the site and in the admin.</summary>
    public string? DisplayName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// The password hash an administrator set as temporary. While the account's hash is still
    /// this one, the site asks for a new password; any change of password ends it by itself.
    /// </summary>
    public string? TemporaryPasswordHash { get; set; }

    public bool HasTemporaryPassword => PasswordHash is not null && PasswordHash == TemporaryPasswordHash;
}

/// <summary>
/// A link to choose the password of an account an administrator created. Only the token's hash
/// is stored. A new link for the same account ends the previous one.
/// </summary>
public class AccountInvite
{
    public int Id { get; set; }

    public Guid UserId { get; set; }

    public required string TokenHash { get; set; }

    /// <summary>
    /// The account's security stamp when the link was made. Identity changes it on every password
    /// change, by any route, so a link stops working once a password is set some other way.
    /// </summary>
    public required string SecurityStamp { get; set; }

    public Guid? CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public bool IsOpen(DateTimeOffset now) => UsedAt is null && ExpiresAt > now;
}

/// <summary>
/// A role: the built-in Administrator, or one the administrators made (Pastor, Prezbiter,
/// Membru, a department). A role with no permissions is a label.
/// </summary>
public class AppRole : IdentityRole<Guid>
{
    public string? Description { get; set; }

    /// <summary>Built in (Administrator): it cannot be renamed, edited or deleted.</summary>
    public bool IsSystem { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public List<RolePermission> Permissions { get; set; } = [];
}

/// <summary>
/// One permission a role grants, from the catalog (<see cref="Domain.Permissions"/>). For a
/// section-scoped permission, <see cref="SectionId"/> names the section; null means every section.
/// </summary>
public class RolePermission
{
    public int Id { get; set; }

    public Guid RoleId { get; set; }

    public required string Permission { get; set; }

    public int? SectionId { get; set; }

    public Section? Section { get; set; }
}

/// <summary>Role names, as constants so a typo is a compile error.</summary>
public static class AppRoles
{
    /// <summary>Can do everything, including managing accounts and roles.</summary>
    public const string Admin = "Administrator";
}
