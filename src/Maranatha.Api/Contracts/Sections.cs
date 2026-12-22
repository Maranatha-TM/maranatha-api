namespace Maranatha.Api.Contracts;

/// <summary>A section in lists and menus.</summary>
public sealed record SectionSummary(int Id, string Slug, string Name, string? Summary);

/// <summary>A section's page.</summary>
public sealed record SectionPage(int Id, string Slug, string Name, string? Summary, string BodyHtml, DateTimeOffset UpdatedAt);

/// <summary>What an editor of the section changes: the page's text.</summary>
public sealed record SaveSectionContentRequest(string? Summary, string? BodyHtml);

public sealed record CreateSectionRequest(string? Name, string? Summary);

/// <summary>A new name; the address (slug) stays, since links to the page are already out there.</summary>
public sealed record RenameSectionRequest(string? Name);

public sealed record ReorderSectionsRequest(IReadOnlyList<int>? Ids);
