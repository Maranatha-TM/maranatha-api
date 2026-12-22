using Maranatha.Domain;

namespace Maranatha.Api.Contracts;

/// <summary>A role, by name: how an account's roles are listed.</summary>
public sealed record RoleRef(Guid Id, string Name);

/// <summary>A permission in a role: on one section, or (<c>SectionId</c> null) on all of them.</summary>
public sealed record GrantDto(string Permission, int? SectionId);

/// <summary>A permission the signed-in account has, with the section it applies to (null: all).</summary>
public sealed record AccountGrant(string Permission, int? SectionId, string? SectionSlug, string? SectionName);

/// <summary>
/// The signed-in account (GET /me): who it is, its roles, and what it may do.
/// <c>MustChangePassword</c>: it signed in with a temporary password; the site asks for a new one.
/// </summary>
public sealed record AccountInfo(
    Guid Id, string Email, string? DisplayName, bool IsAdmin, bool MustChangePassword,
    IReadOnlyList<RoleRef> Roles, IReadOnlyList<AccountGrant> Permissions);

/// <summary>Someone creating their own account: it starts with no roles.</summary>
public sealed record SignupRequest(string? Email, string? Password, string? DisplayName);

/// <summary>Where an account stands: in use, on a temporary password, or waiting for its invitation link.</summary>
public enum AccountState
{
    Active,
    TemporaryPassword,
    Invited,
}

public sealed record UpdateAccountRequest(string? DisplayName);

/// <summary>
/// An account in the admin's list. <c>EmailVerified</c> is false for a sign-up (nothing is checked
/// yet): before giving such an account a role, make sure it is the person you think.
/// </summary>
public sealed record UserRow(
    Guid Id, string Email, string? DisplayName, bool EmailVerified, bool IsAdmin, AccountState State,
    IReadOnlyList<RoleRef> Roles, DateTimeOffset CreatedAt);

/// <summary>
/// A new account with its roles. With a <c>Password</c>, that is a temporary one: they sign in
/// with it at once and the site asks them for their own. Without one, the answer carries an
/// invitation link for them to choose it.
/// </summary>
public sealed record CreateUserRequest(string? Email, string? DisplayName, string? Password, IReadOnlyList<Guid>? RoleIds);

/// <summary>A link to choose a password, to send them (valid until <c>ExpiresAt</c>).</summary>
public sealed record InviteLink(string Url, DateTimeOffset ExpiresAt);

/// <summary>The created account, and its invitation link when it was made without a password.</summary>
public sealed record UserCreated(UserRow User, InviteLink? Invite);

/// <summary>Who an invitation link is for (GET /invites/{token}).</summary>
public sealed record InviteInfo(string Email, string? DisplayName);

public sealed record AcceptInviteRequest(string? Password, string? DisplayName);

/// <summary>The account's name and its whole set of roles (Administrator included).</summary>
public sealed record UpdateUserRequest(string? DisplayName, IReadOnlyList<Guid>? RoleIds);

/// <summary>A temporary password an administrator sets for someone who forgot theirs.</summary>
public sealed record SetPasswordRequest(string? Password);

/// <summary>A role with what it grants and how many accounts have it.</summary>
public sealed record RoleDto(
    Guid Id, string Name, string? Description, bool IsSystem, IReadOnlyList<GrantDto> Permissions, int MemberCount);

public sealed record SaveRoleRequest(string? Name, string? Description, IReadOnlyList<GrantDto>? Permissions);

/// <summary>One permission of the catalog, for the role editor.</summary>
public sealed record PermissionInfoDto(string Key, string Label, string Description, PermissionScope Scope);
