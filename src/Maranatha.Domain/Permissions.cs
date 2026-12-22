namespace Maranatha.Domain;

/// <summary>What a permission applies to.</summary>
public enum PermissionScope
{
    /// <summary>The whole site.</summary>
    Site,

    /// <summary>One section (a department's page), or all of them.</summary>
    Section,
}

/// <summary>One entry of the catalog: what admins can put in a role.</summary>
public sealed record PermissionInfo(string Key, PermissionScope Scope, string Label, string Description);

/// <summary>
/// Every permission a role can grant. The catalog is code, not data: each permission is
/// enforced by the endpoints that check it, so one that exists only in the database would
/// grant nothing. Add a permission here together with the endpoint that enforces it.
///
/// Administrators are not in the catalog: the Administrator role can do everything,
/// including what is listed here.
/// </summary>
public static class Permissions
{
    public const string SectionEdit = "section.edit";

    public static readonly IReadOnlyList<PermissionInfo> All =
    [
        new(SectionEdit, PermissionScope.Section, "Editează pagina",
            "Schimbă descrierea și conținutul paginii: a unui departament anume, sau a tuturor."),
    ];

    public static PermissionInfo? Find(string? key) => All.FirstOrDefault(p => p.Key == key);
}
