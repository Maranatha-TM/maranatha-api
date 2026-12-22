using Maranatha.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace Maranatha.Api.Setup;

/// <summary>One entry of <c>Bootstrap:Admins</c>.</summary>
public sealed class BootstrapAdmin
{
    public string? Email { get; set; }

    /// <summary>Used only to create the account. An existing account's password is never changed.</summary>
    public string? Password { get; set; }

    public string? DisplayName { get; set; }
}

public static class StartupTasks
{
    /// <summary>
    /// Creates the built-in Administrator role, then makes sure everyone in <c>Bootstrap:Admins</c>
    /// is an administrator. That is how the first accounts exist: written by the server's
    /// configuration, which only someone with access to the server can change.
    ///
    /// - An existing account gets the role if it lacks it; its password is left alone, so it can
    ///   be changed afterwards and a restart doesn't undo that.
    /// - A missing account is created with the configured password (skipped, and logged, without one).
    /// </summary>
    public static async Task RunAsync(IServiceProvider services, IConfiguration configuration, ILogger logger)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();

        var roles = sp.GetRequiredService<RoleManager<AppRole>>();
        if (!await roles.RoleExistsAsync(AppRoles.Admin))
        {
            await roles.CreateAsync(new AppRole
            {
                Name = AppRoles.Admin,
                Description = "Poate face orice, inclusiv să administreze conturile și rolurile.",
                IsSystem = true,
                CreatedAt = now,
            });
        }

        var users = sp.GetRequiredService<UserManager<AppUser>>();
        foreach (var entry in configuration.GetSection("Bootstrap:Admins").Get<BootstrapAdmin[]>() ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry.Email))
            {
                continue;
            }

            var email = entry.Email.Trim();
            var user = await users.FindByEmailAsync(email);
            if (user is null)
            {
                if (string.IsNullOrEmpty(entry.Password))
                {
                    logger.LogWarning("Bootstrap admin {Email} has no account and no password configured; skipped.", email);
                    continue;
                }

                user = new AppUser
                {
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true,
                    DisplayName = string.IsNullOrWhiteSpace(entry.DisplayName) ? null : entry.DisplayName.Trim(),
                    CreatedAt = now,
                };
                var created = await users.CreateAsync(user, entry.Password);
                if (!created.Succeeded)
                {
                    logger.LogError("Bootstrap admin {Email} could not be created: {Errors}", email,
                        string.Join("; ", created.Errors.Select(e => e.Description)));
                    continue;
                }

                logger.LogInformation("Created bootstrap admin {Email}.", email);
            }

            if (!await users.IsInRoleAsync(user, AppRoles.Admin))
            {
                await users.AddToRoleAsync(user, AppRoles.Admin);
                logger.LogInformation("Granted Administrator to {Email}.", email);
            }
        }
    }
}
