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

/// <summary>Accounts, for administrators: create, set roles, reset a password, delete.</summary>
public static class AdminUserEndpoints
{
    public static RouteGroupBuilder MapAdminUsers(this RouteGroupBuilder admin)
    {
        admin.MapGet("/users", async (string? q, MaranathaDbContext db, CancellationToken ct) =>
            TypedResults.Ok(await ListAsync(db, q, null, ct)))
            .WithSummary("Every account with its roles and state. q searches the name and the email.");

        admin.MapGet("/users/{id:guid}", async Task<Results<Ok<UserRow>, NotFound>> (
            Guid id, MaranathaDbContext db, CancellationToken ct) =>
            (await ListAsync(db, null, id, ct)).FirstOrDefault() is { } row
                ? TypedResults.Ok(row)
                : TypedResults.NotFound());

        admin.MapPost("/users", async Task<Results<Created<UserCreated>, ValidationProblem>> (
            [FromBody] CreateUserRequest req, UserManager<AppUser> users, Invites invites, MaranathaDbContext db,
            TimeProvider clock, ClaimsPrincipal principal, HttpContext http, CancellationToken ct) =>
        {
            var v = new Validation();
            var email = v.Email("email", req.Email, required: true);
            var name = v.Text("displayName", req.DisplayName, Limits.Name, false, "");
            var roles = await RoleNamesAsync(db, req.RoleIds, v, ct);
            if (!v.IsValid)
            {
                return v.Problem();
            }

            var user = new AppUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = name,
                CreatedAt = clock.GetUtcNow(),
            };
            var withPassword = !string.IsNullOrEmpty(req.Password);
            var created = withPassword ? await users.CreateAsync(user, req.Password!) : await users.CreateAsync(user);
            if (!created.Succeeded)
            {
                return Problems.Identity(created);
            }

            if (withPassword)
            {
                user.TemporaryPasswordHash = user.PasswordHash;
                Accounts.Check(await users.UpdateAsync(user));
            }

            if (roles.Count > 0)
            {
                Accounts.Check(await users.AddToRolesAsync(user, roles));
            }

            var invite = withPassword ? null : await invites.CreateAsync(user.Id, principal.UserId(), ct);
            var row = (await ListAsync(db, null, user.Id, ct)).Single();
            return TypedResults.Created(http.Request.PathBase.Add($"/admin/users/{user.Id}").Value, new UserCreated(row, invite));
        })
            .WithSummary("Create an account with its roles: with a temporary password, or (no password) with an invitation link to send them.");

        admin.MapPut("/users/{id:guid}", async Task<Results<Ok<UserRow>, NotFound, ValidationProblem>> (
            Guid id, [FromBody] UpdateUserRequest req, UserManager<AppUser> users, MaranathaDbContext db,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var user = await users.FindByIdAsync(id.ToString());
            if (user is null)
            {
                return TypedResults.NotFound();
            }

            var v = new Validation();
            var name = v.Text("displayName", req.DisplayName, Limits.Name, false, "");
            var wanted = await RoleNamesAsync(db, req.RoleIds, v, ct);
            var current = await users.GetRolesAsync(user);

            if (current.Contains(AppRoles.Admin) && !wanted.Contains(AppRoles.Admin) && id == principal.UserId())
            {
                v.Add("roleIds", "Nu vă puteți scoate singur din administratori.");
            }

            if (!v.IsValid)
            {
                return v.Problem();
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            user.DisplayName = name;
            Accounts.Check(await users.UpdateAsync(user));

            var remove = current.Except(wanted).ToList();
            var add = wanted.Except(current).ToList();
            if (remove.Count > 0)
            {
                Accounts.Check(await users.RemoveFromRolesAsync(user, remove));
            }

            if (add.Count > 0)
            {
                Accounts.Check(await users.AddToRolesAsync(user, add));
            }

            // Counted after the change and inside the transaction: two administrators demoting each
            // other at the same moment can't leave none.
            if (await Accounts.AdminCountAsync(db, ct) == 0)
            {
                return Problems.Field("roleIds", "Trebuie să rămână cel puțin un administrator.");
            }

            await tx.CommitAsync(ct);
            return TypedResults.Ok((await ListAsync(db, null, id, ct)).Single());
        })
            .WithSummary("Set an account's name and its whole set of roles. Making someone an administrator is giving them that role.");

        admin.MapPost("/users/{id:guid}/password", async Task<Results<NoContent, NotFound, ValidationProblem>> (
            Guid id, [FromBody] SetPasswordRequest req, UserManager<AppUser> users) =>
        {
            var user = await users.FindByIdAsync(id.ToString());
            if (user is null)
            {
                return TypedResults.NotFound();
            }

            if (string.IsNullOrEmpty(req.Password))
            {
                return Problems.Field("password", "Alegeți o parolă.");
            }

            var result = await users.HasPasswordAsync(user)
                ? await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), req.Password)
                : await users.AddPasswordAsync(user, req.Password);
            if (result.Errors.Any(e => e.Code == "SameAsTemporary"))
            {
                return Problems.Field("password", "Alegeți altă parolă temporară decât cea de acum.");
            }

            if (!result.Succeeded)
            {
                return Problems.Identity(result);
            }

            // The new password changed the security stamp: their open sessions and links end here.
            user.TemporaryPasswordHash = user.PasswordHash;
            Accounts.Check(await users.UpdateAsync(user));
            await Accounts.UnlockAsync(users, user);
            return TypedResults.NoContent();
        })
            .WithSummary("Give someone a temporary password (they forgot theirs); the site asks them to change it.");

        admin.MapPost("/users/{id:guid}/invite", async Task<Results<Ok<InviteLink>, NotFound>> (
            Guid id, Invites invites, MaranathaDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
            await db.Users.AnyAsync(u => u.Id == id, ct)
                ? TypedResults.Ok(await invites.CreateAsync(id, principal.UserId(), ct))
                : TypedResults.NotFound())
            .WithSummary("A new link for them to choose a password (the previous link stops working). Also how a forgotten password is reset.");

        admin.MapDelete("/users/{id:guid}", async Task<Results<NoContent, NotFound, ValidationProblem>> (
            Guid id, UserManager<AppUser> users, MaranathaDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (id == principal.UserId())
            {
                return Problems.Field("id", "Nu vă puteți șterge propriul cont.");
            }

            var user = await users.FindByIdAsync(id.ToString());
            if (user is null)
            {
                return TypedResults.NotFound();
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            Accounts.Check(await users.DeleteAsync(user));
            if (await Accounts.AdminCountAsync(db, ct) == 0)
            {
                return Problems.Field("id", "Trebuie să rămână cel puțin un administrator.");
            }

            await tx.CommitAsync(ct);
            return TypedResults.NoContent();
        })
            .WithSummary("Delete an account (not your own). Its sign-in stops working at once.");

        return admin;
    }

    private static async Task<List<UserRow>> ListAsync(MaranathaDbContext db, string? q, Guid? id, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking();
        if (id is { } one)
        {
            query = query.Where(u => u.Id == one);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = SearchText.Contains(q);
            query = query.Where(u => EF.Functions.Like(SearchText.Fold(u.Email!), term)
                || (u.DisplayName != null && EF.Functions.Like(SearchText.Fold(u.DisplayName), term)));
        }

        var users = await query.OrderBy(u => u.DisplayName ?? u.Email).ToListAsync(ct);
        var ids = users.Select(u => u.Id).ToList();
        var roles = await Accounts.RolesOfAsync(db, ids, ct);

        return users.Select(u =>
        {
            var r = roles.GetValueOrDefault(u.Id, []);
            // No password yet: waiting for its invitation link (open or expired; the admin can make a new one).
            var state = u.PasswordHash is null ? AccountState.Invited
                : u.HasTemporaryPassword ? AccountState.TemporaryPassword
                : AccountState.Active;
            return new UserRow(u.Id, u.Email!, u.DisplayName, u.EmailConfirmed, r.Any(x => x.Name == AppRoles.Admin), state, r, u.CreatedAt);
        }).ToList();
    }

    /// <summary>The names of the roles asked for; an unknown id is a field error.</summary>
    private static async Task<List<string>> RoleNamesAsync(
        MaranathaDbContext db, IReadOnlyList<Guid>? ids, Validation v, CancellationToken ct)
    {
        var wanted = (ids ?? []).Distinct().ToList();
        if (wanted.Count == 0)
        {
            return [];
        }

        var names = await db.Roles.Where(r => wanted.Contains(r.Id)).Select(r => r.Name!).ToListAsync(ct);
        if (names.Count != wanted.Count)
        {
            v.Add("roleIds", "Unul dintre roluri nu mai există.");
        }

        return names;
    }
}
