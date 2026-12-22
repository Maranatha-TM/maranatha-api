using Maranatha.Api.Contracts;
using Maranatha.Api.Setup;
using Maranatha.Domain;
using Maranatha.Infrastructure;
using Maranatha.Infrastructure.Identity;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Maranatha.Api.Endpoints;

/// <summary>Roles and what they grant, for administrators. Administrator itself is fixed.</summary>
public static class AdminRoleEndpoints
{
    public static RouteGroupBuilder MapAdminRoles(this RouteGroupBuilder admin)
    {
        admin.MapGet("/permissions", () => TypedResults.Ok(
                Permissions.All.Select(p => new PermissionInfoDto(p.Key, p.Label, p.Description, p.Scope)).ToList()))
            .WithSummary("Everything a role can grant, for the role editor. Administrator can do all of it and more.");

        admin.MapGet("/roles", async (MaranathaDbContext db, CancellationToken ct) =>
            TypedResults.Ok(await ListAsync(db, null, ct)))
            .WithSummary("Every role: Administrator first, then by name, with what each grants and how many accounts have it.");

        admin.MapPost("/roles", async Task<Results<Created<RoleDto>, ValidationProblem>> (
            [FromBody] SaveRoleRequest req, RoleManager<AppRole> roles, MaranathaDbContext db, TimeProvider clock,
            HttpContext http, CancellationToken ct) =>
        {
            var v = new Validation();
            var (name, description, grants) = await ValidateAsync(req, null, roles, db, v, ct);
            if (!v.IsValid)
            {
                return v.Problem();
            }

            var role = new AppRole
            {
                Name = name,
                NormalizedName = roles.NormalizeKey(name),
                Description = description,
                CreatedAt = clock.GetUtcNow(),
                Permissions = [.. grants.Select(g => new RolePermission { Permission = g.Permission, SectionId = g.SectionId })],
            };
            db.Roles.Add(role);
            await db.SaveChangesAsync(ct);

            return TypedResults.Created(http.Request.PathBase.Add($"/admin/roles/{role.Id}").Value,
                (await ListAsync(db, role.Id, ct)).Single());
        })
            .WithSummary("Create a role. With no permissions it is a label (Membru, Prezbiter).");

        admin.MapPut("/roles/{id:guid}", async Task<Results<Ok<RoleDto>, NotFound, ValidationProblem>> (
            Guid id, [FromBody] SaveRoleRequest req, RoleManager<AppRole> roles, MaranathaDbContext db, CancellationToken ct) =>
        {
            var role = await db.Roles.Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == id, ct);
            if (role is null)
            {
                return TypedResults.NotFound();
            }

            if (role.IsSystem)
            {
                return Problems.Field("id", "Rolul Administrator nu se poate schimba.");
            }

            var v = new Validation();
            var (name, description, grants) = await ValidateAsync(req, id, roles, db, v, ct);
            if (!v.IsValid)
            {
                return v.Problem();
            }

            role.Name = name;
            role.NormalizedName = roles.NormalizeKey(name);
            role.Description = description;
            role.ConcurrencyStamp = Guid.NewGuid().ToString();

            // Keep what stays, so the unique (role, permission, section) index never sees a duplicate.
            var stale = role.Permissions.Where(p => !grants.Contains(new GrantDto(p.Permission, p.SectionId))).ToList();
            db.RolePermissions.RemoveRange(stale);
            foreach (var g in grants.Where(g => !role.Permissions.Any(p => p.Permission == g.Permission && p.SectionId == g.SectionId)))
            {
                role.Permissions.Add(new RolePermission { Permission = g.Permission, SectionId = g.SectionId });
            }

            await db.SaveChangesAsync(ct);
            return TypedResults.Ok((await ListAsync(db, id, ct)).Single());
        })
            .WithSummary("Rename a role and set its whole set of permissions. Applies at once to everyone who has it.");

        admin.MapDelete("/roles/{id:guid}", async Task<Results<NoContent, NotFound, ValidationProblem>> (
            Guid id, RoleManager<AppRole> roles) =>
        {
            var role = await roles.FindByIdAsync(id.ToString());
            if (role is null)
            {
                return TypedResults.NotFound();
            }

            if (role.IsSystem)
            {
                return Problems.Field("id", "Rolul Administrator nu se poate șterge.");
            }

            Accounts.Check(await roles.DeleteAsync(role));
            return TypedResults.NoContent();
        })
            .WithSummary("Delete a role. The accounts that had it keep their other roles.");

        return admin;
    }

    private static async Task<(string Name, string? Description, List<GrantDto> Grants)> ValidateAsync(
        SaveRoleRequest req, Guid? selfId, RoleManager<AppRole> roles, MaranathaDbContext db, Validation v, CancellationToken ct)
    {
        var name = v.Text("name", req.Name, Limits.Name, true, "Scrieți numele rolului.") ?? "";
        var description = v.Text("description", req.Description, Limits.Description, false, "");

        if (name.Length > 0)
        {
            var normalized = roles.NormalizeKey(name);
            if (await db.Roles.AnyAsync(r => r.NormalizedName == normalized && r.Id != selfId, ct))
            {
                v.Add("name", "Există deja un rol cu acest nume.");
            }
        }

        var grants = new List<GrantDto>();
        var sectionIds = await db.Sections.Select(s => s.Id).ToListAsync(ct);
        var asked = req.Permissions ?? [];
        for (var i = 0; i < asked.Count; i++)
        {
            var g = asked[i];
            if (g is null)
            {
                v.Add($"permissions[{i}]", "Permisiunea lipsește.");
                continue;
            }

            var info = Permissions.Find(g.Permission);
            if (info is null)
            {
                v.Add($"permissions[{i}].permission", "Permisiunea nu există.");
                continue;
            }

            if (info.Scope == PermissionScope.Site && g.SectionId is not null)
            {
                v.Add($"permissions[{i}].sectionId", "Această permisiune nu se dă pe o secțiune.");
                continue;
            }

            if (g.SectionId is { } sid && !sectionIds.Contains(sid))
            {
                v.Add($"permissions[{i}].sectionId", "Secțiunea nu există.");
                continue;
            }

            var grant = new GrantDto(info.Key, g.SectionId);
            if (!grants.Contains(grant))
            {
                grants.Add(grant);
            }
        }

        return (name, description, grants);
    }

    private static async Task<List<RoleDto>> ListAsync(MaranathaDbContext db, Guid? id, CancellationToken ct)
    {
        var query = db.Roles.AsNoTracking().Include(r => r.Permissions).AsQueryable();
        if (id is { } one)
        {
            query = query.Where(r => r.Id == one);
        }

        var roles = await query.ToListAsync(ct);
        var counts = await db.UserRoles.GroupBy(ur => ur.RoleId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        return roles
            .OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
            .Select(r => new RoleDto(r.Id, r.Name!, r.Description, r.IsSystem,
                [.. r.Permissions.OrderBy(p => p.Permission).ThenBy(p => p.SectionId).Select(p => new GrantDto(p.Permission, p.SectionId))],
                counts.GetValueOrDefault(r.Id)))
            .ToList();
    }
}
