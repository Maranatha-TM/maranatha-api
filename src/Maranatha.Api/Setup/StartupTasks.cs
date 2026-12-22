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
    /// Creates the built-in Administrator role, then, while there is no administrator at all, makes
    /// the accounts in <c>Bootstrap:Admins</c> administrators. That is how the first ones exist:
    /// written by the server's configuration, which only someone with access to the server can
    /// change. From then on administrators are made in the admin, and a restart changes nothing:
    /// removing or deleting one of these accounts stays done.
    ///
    /// - A missing account is created with the configured password (skipped, and logged, without one).
    /// - An existing account gets the role only if its email is verified. Sign-up is open and
    ///   checks nothing, so a stranger could otherwise sign up with a configured address first.
    /// </summary>
    public static async Task RunAsync(IServiceProvider services, IConfiguration configuration, ILogger logger)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();

        var roles = sp.GetRequiredService<RoleManager<AppRole>>();
        if (!await roles.RoleExistsAsync(AppRoles.Admin))
        {
            var created = await roles.CreateAsync(new AppRole
            {
                Name = AppRoles.Admin,
                Description = "Poate face orice, inclusiv să administreze conturile și rolurile.",
                IsSystem = true,
                CreatedAt = now,
            });
            if (!created.Succeeded)
            {
                throw new InvalidOperationException("The Administrator role could not be created: "
                    + string.Join("; ", created.Errors.Select(e => e.Description)));
            }
        }

        var users = sp.GetRequiredService<UserManager<AppUser>>();
        var entries = configuration.GetSection("Bootstrap:Admins").Get<BootstrapAdmin[]>() ?? [];
        if (entries.Length == 0 || (await users.GetUsersInRoleAsync(AppRoles.Admin)).Count > 0)
        {
            return;
        }

        foreach (var entry in entries)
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
            else if (!user.EmailConfirmed)
            {
                logger.LogError(
                    "Bootstrap admin {Email} matches an account whose email is not verified (a sign-up): NOT made an administrator.",
                    email);
                continue;
            }

            var granted = await users.AddToRoleAsync(user, AppRoles.Admin);
            if (granted.Succeeded)
            {
                logger.LogInformation("Granted Administrator to {Email}.", email);
            }
            else
            {
                logger.LogError("Bootstrap admin {Email} could not be made an administrator: {Errors}", email,
                    string.Join("; ", granted.Errors.Select(e => e.Description)));
            }
        }
    }
}
