using System.Security.Claims;
using Maranatha.Api.Contracts;
using Maranatha.Api.Setup;
using Maranatha.Domain;
using Maranatha.Domain.Entities;
using Maranatha.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Maranatha.Api.Endpoints;

/// <summary>
/// Sections: a department's (or the pastor's, or the committee's) page. Anyone reads them;
/// whoever has <see cref="Permissions.SectionEdit"/> on one edits its page; administrators create,
/// rename, order and delete them.
/// </summary>
public static class SectionEndpoints
{
    public static IEndpointRouteBuilder MapSections(this IEndpointRouteBuilder app)
    {
        var sections = app.MapGroup("/sections").WithTags("Sections");

        sections.MapGet("", async (MaranathaDbContext db, CancellationToken ct) => TypedResults.Ok(await ListAsync(db, ct)))
            .WithSummary("Every section, in the site's order.");

        sections.MapGet("/{slug}", async Task<Results<Ok<SectionPage>, NotFound>> (
            string slug, MaranathaDbContext db, CancellationToken ct) =>
            await db.Sections.AsNoTracking().FirstOrDefaultAsync(s => s.Slug == slug, ct) is { } s
                ? TypedResults.Ok(Page(s))
                : TypedResults.NotFound())
            .WithSummary("One section's page.");

        sections.MapPut("/{id:int}", async Task<Results<Ok<SectionPage>, NotFound, UnauthorizedHttpResult, ForbidHttpResult, ValidationProblem>> (
            int id, [FromBody] SaveSectionContentRequest req, ClaimsPrincipal principal, Access access,
            MaranathaDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var section = await db.Sections.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (section is null)
            {
                return TypedResults.NotFound();
            }

            // A session that no longer counts (password changed, account deleted) is asked to sign in
            // again; a valid one without the permission is refused.
            if (await access.ForAsync(principal, ct) is not { } a)
            {
                return TypedResults.Unauthorized();
            }

            if (!a.Can(Permissions.SectionEdit, id))
            {
                return TypedResults.Forbid();
            }

            var v = new Validation();
            var summary = v.Text("summary", req.Summary, Limits.Summary, false, "");
            var body = Html.Sanitize(req.BodyHtml);
            if (body.Length > Limits.BodyHtml)
            {
                v.Add("bodyHtml", "Pagina este prea lungă.");
            }

            if (!v.IsValid)
            {
                return v.Problem();
            }

            section.Summary = summary;
            section.BodyHtml = body;
            section.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(Page(section));
        })
            .RequireAuthorization()
            .WithSummary("Save a section's page. Needs section.edit on it (or on every section), or Administrator.");

        return app;
    }

    public static RouteGroupBuilder MapAdminSections(this RouteGroupBuilder admin)
    {
        admin.MapPost("/sections", async Task<Results<Created<SectionPage>, ValidationProblem>> (
            [FromBody] CreateSectionRequest req, MaranathaDbContext db, TimeProvider clock, HttpContext http,
            CancellationToken ct) =>
        {
            var v = new Validation();
            var name = v.Text("name", req.Name, Limits.Name, true, "Scrieți numele secțiunii.");
            var summary = v.Text("summary", req.Summary, Limits.Summary, false, "");
            if (!v.IsValid)
            {
                return v.Problem();
            }

            var now = clock.GetUtcNow();
            var section = new Section
            {
                Name = name!,
                Slug = await UniqueSlugAsync(db, Slug.From(name!), ct),
                Summary = summary,
                SortOrder = (await db.Sections.MaxAsync(s => (int?)s.SortOrder, ct) ?? 0) + 1,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Sections.Add(section);
            await db.SaveChangesAsync(ct);
            return TypedResults.Created(http.Request.PathBase.Add($"/sections/{section.Slug}").Value, Page(section));
        })
            .WithSummary("Create a section (last in the order). Its address comes from the name and then stays.");

        admin.MapPatch("/sections/{id:int}", async Task<Results<Ok<SectionPage>, NotFound, ValidationProblem>> (
            int id, [FromBody] RenameSectionRequest req, MaranathaDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var section = await db.Sections.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (section is null)
            {
                return TypedResults.NotFound();
            }

            var v = new Validation();
            var name = v.Text("name", req.Name, Limits.Name, true, "Scrieți numele secțiunii.");
            if (!v.IsValid)
            {
                return v.Problem();
            }

            section.Name = name!;
            section.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(Page(section));
        })
            .WithSummary("Rename a section. Its address stays: links to it are already out there.");

        admin.MapPut("/sections/order", async Task<Results<Ok<List<SectionSummary>>, ValidationProblem>> (
            [FromBody] ReorderSectionsRequest req, MaranathaDbContext db, CancellationToken ct) =>
        {
            var sections = await db.Sections.ToListAsync(ct);
            var ids = req.Ids ?? [];
            if (ids.Count != sections.Count || ids.Distinct().Count() != ids.Count || !sections.All(s => ids.Contains(s.Id)))
            {
                return Problems.Field("ids", "Trimiteți fiecare secțiune exact o dată.");
            }

            foreach (var s in sections)
            {
                s.SortOrder = ids.ToList().IndexOf(s.Id) + 1;
            }

            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(await ListAsync(db, ct));
        })
            .WithSummary("Set the order the sections appear in.");

        admin.MapDelete("/sections/{id:int}", async Task<Results<NoContent, NotFound>> (
            int id, MaranathaDbContext db, CancellationToken ct) =>
            await db.Sections.Where(s => s.Id == id).ExecuteDeleteAsync(ct) == 0
                ? TypedResults.NotFound()
                : TypedResults.NoContent())
            .WithSummary("Delete a section and its page. What roles granted on it goes too.");

        return admin;
    }

    private static Task<List<SectionSummary>> ListAsync(MaranathaDbContext db, CancellationToken ct) =>
        db.Sections.AsNoTracking().OrderBy(s => s.SortOrder)
            .Select(s => new SectionSummary(s.Id, s.Slug, s.Name, s.Summary))
            .ToListAsync(ct);

    private static SectionPage Page(Section s) => new(s.Id, s.Slug, s.Name, s.Summary, s.BodyHtml, s.UpdatedAt);

    private static async Task<string> UniqueSlugAsync(MaranathaDbContext db, string baseSlug, CancellationToken ct)
    {
        var slug = baseSlug;
        for (var n = 2; await db.Sections.AnyAsync(s => s.Slug == slug, ct); n++)
        {
            slug = $"{baseSlug}-{n}";
        }

        return slug;
    }
}
