namespace Maranatha.Domain.Entities;

/// <summary>
/// A part of the church with its own page: a department (Tineret, Muzică), the pastor's
/// corner, the committee. Admins create and name them; who edits one's page is a
/// permission (<see cref="Permissions.SectionEdit"/>) given through a role.
/// </summary>
public class Section
{
    public int Id { get; set; }

    /// <summary>The page's address (/sectiuni/{slug}); set from the name once, then kept.</summary>
    public required string Slug { get; set; }

    public required string Name { get; set; }

    /// <summary>One or two sentences for lists and cards.</summary>
    public string? Summary { get; set; }

    /// <summary>The page itself, sanitized HTML from the editor.</summary>
    public string BodyHtml { get; set; } = "";

    public int SortOrder { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
