using System.Security.Cryptography;
using System.Text;
using Maranatha.Api.Contracts;
using Maranatha.Infrastructure;
using Maranatha.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace Maranatha.Api.Setup;

/// <summary>
/// Links to choose the password of an account an administrator created. There is no email yet:
/// the admin copies the link and sends it however they like. The site's page for it is
/// <see cref="SitePath"/>, under <c>Site:Url</c>.
/// </summary>
public sealed class Invites(MaranathaDbContext db, TimeProvider clock, IConfiguration configuration)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>The site's page that reads <c>?token=</c> and asks for the password.</summary>
    public const string SitePath = "/cont/activare";

    /// <summary>Ends the account's open link, if any, and makes a new one.</summary>
    public async Task<InviteLink> CreateAsync(Guid userId, Guid? createdBy, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.AccountInvites.Where(i => i.UserId == userId && i.UsedAt == null && i.ExpiresAt > now)
            .ExecuteUpdateAsync(i => i.SetProperty(x => x.ExpiresAt, now), ct);

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expires = now + Lifetime;
        db.AccountInvites.Add(new AccountInvite
        {
            UserId = userId,
            TokenHash = Hash(token),
            CreatedByUserId = createdBy,
            CreatedAt = now,
            ExpiresAt = expires,
        });
        await db.SaveChangesAsync(ct);

        var site = (configuration["Site:Url"] ?? "").TrimEnd('/');
        return new InviteLink($"{site}{SitePath}?token={token}", expires);
    }

    /// <summary>The link's invitation while it can still be used: not used, not expired, not replaced.</summary>
    public async Task<AccountInvite?> FindOpenAsync(string token, CancellationToken ct)
    {
        var hash = Hash(token);
        var invite = await db.AccountInvites.FirstOrDefaultAsync(i => i.TokenHash == hash, ct);
        return invite is not null && invite.IsOpen(clock.GetUtcNow()) ? invite : null;
    }

    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
