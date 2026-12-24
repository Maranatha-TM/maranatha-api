using System.Net.Mail;
using Maranatha.Infrastructure;
using Maranatha.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace Maranatha.Api.Setup;

/// <summary>
/// <c>Maranatha.Api admins …</c>: administrator accounts straight in the database, from the server,
/// while the API keeps running. Nothing is emailed and there is no HTTP endpoint for it: only
/// someone with access to the server can run it. On the Plesk server it runs through
/// <c>~/maranatha-api/bin/maranatha-admin</c> (deploy/plesk/README.md).
///
///   admins add &lt;email&gt; [display name]    the password is read from the first line of stdin
///   admins list
///
/// <c>add</c> creates the account or takes the existing one, writes the password as given (the
/// site's rules don't apply: it is ours to choose, a short one included), verifies the email,
/// lifts a lockout, ends the sessions and links opened before, and makes it an administrator.
/// </summary>
public static class AdminCommand
{
    public static bool Matches(string[] args) => args.Length > 0 && args[0] == "admins";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextReader stdin, TextWriter stdout)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<UserManager<AppUser>>();

        switch (args.Length > 1 ? args[1] : "")
        {
            case "list":
                foreach (var u in (await users.GetUsersInRoleAsync(AppRoles.Admin)).OrderBy(u => u.Email))
                {
                    await stdout.WriteLineAsync($"{u.Email}\t{u.DisplayName}");
                }

                return 0;

            case "add" when args.Length >= 3:
                var email = args[2].Trim();
                if (!MailAddress.TryCreate(email, out var parsed) || parsed.Address != email)
                {
                    await stdout.WriteLineAsync($"Not an email address: {email}");
                    return 2;
                }

                var password = (await stdin.ReadLineAsync())?.TrimEnd('\r');
                if (string.IsNullOrEmpty(password))
                {
                    await stdout.WriteLineAsync("Give the password on the first line of stdin.");
                    return 2;
                }

                var displayName = args.Length > 3 ? string.Join(' ', args[3..]).Trim() : null;
                if (displayName?.Length > Limits.Name)
                {
                    await stdout.WriteLineAsync($"The display name is longer than {Limits.Name} characters.");
                    return 2;
                }

                var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
                var user = await users.FindByEmailAsync(email);
                var existed = user is not null;
                if (user is null)
                {
                    user = new AppUser { UserName = email, Email = email, CreatedAt = now };
                    var created = await users.CreateAsync(user);
                    if (!created.Succeeded)
                    {
                        await stdout.WriteLineAsync(string.Join(Environment.NewLine, created.Errors.Select(e => e.Description)));
                        return 1;
                    }
                }

                if (!string.IsNullOrEmpty(displayName))
                {
                    user.DisplayName = displayName;
                }

                // Written as given, past the password validators: this is ours to set.
                user.PasswordHash = users.PasswordHasher.HashPassword(user, password);
                user.TemporaryPasswordHash = null;
                user.EmailConfirmed = true;
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
                user.TwoFactorEnabled = false;

                // A new stamp saves all of the above and ends every session and link opened before.
                var saved = await users.UpdateSecurityStampAsync(user);
                if (!saved.Succeeded)
                {
                    await stdout.WriteLineAsync(string.Join(Environment.NewLine, saved.Errors.Select(e => e.Description)));
                    return 1;
                }

                if (!await users.IsInRoleAsync(user, AppRoles.Admin))
                {
                    var granted = await users.AddToRoleAsync(user, AppRoles.Admin);
                    if (!granted.Succeeded)
                    {
                        await stdout.WriteLineAsync(string.Join(Environment.NewLine, granted.Errors.Select(e => e.Description)));
                        return 1;
                    }
                }

                await stdout.WriteLineAsync(existed
                    ? $"{email} is an administrator; its password was set."
                    : $"{email} is now an administrator.");
                return 0;

            default:
                await stdout.WriteLineAsync("usage: admins add <email> [display name]   (password on stdin)\n       admins list");
                return 2;
        }
    }
}
