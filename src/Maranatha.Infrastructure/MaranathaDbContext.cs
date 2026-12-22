using Maranatha.Domain.Entities;
using Maranatha.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Maranatha.Infrastructure;

public class MaranathaDbContext(DbContextOptions<MaranathaDbContext> options)
    : IdentityDbContext<AppUser, AppRole, Guid>(options)
{
    public DbSet<Section> Sections => Set<Section>();

    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();

    public DbSet<AccountInvite> AccountInvites => Set<AccountInvite>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Every DateTimeOffset, nullable ones included: see UtcTextConverter.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTextConverter>();
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.HasDbFunction(typeof(SearchText).GetMethod(nameof(SearchText.Fold))!)
            .HasName(SearchText.FunctionName);

        // Identity names its own tables ("AspNetUsers"), which the snake-case convention
        // leaves alone; these match the rest of the schema.
        builder.Entity<AppUser>().ToTable("users");
        builder.Entity<AppRole>().ToTable("roles");
        builder.Entity<IdentityUserRole<Guid>>().ToTable("user_roles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims");

        builder.Entity<AppUser>(e =>
        {
            e.Property(x => x.DisplayName).HasMaxLength(Limits.Name);
            e.Ignore(x => x.HasTemporaryPassword);
        });

        builder.Entity<AppRole>(e =>
        {
            e.Property(x => x.Description).HasMaxLength(Limits.Description);
            e.HasMany(x => x.Permissions).WithOne().HasForeignKey(p => p.RoleId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<RolePermission>(e =>
        {
            e.ToTable("role_permissions");
            e.Property(x => x.Permission).HasMaxLength(64);
            // Removing a section removes what was granted on it.
            e.HasOne(x => x.Section).WithMany().HasForeignKey(x => x.SectionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.RoleId, x.Permission, x.SectionId }).IsUnique();
        });

        builder.Entity<AccountInvite>(e =>
        {
            e.ToTable("account_invites");
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Section>(e =>
        {
            e.ToTable("sections");
            e.Property(x => x.Slug).HasMaxLength(Limits.Slug);
            e.Property(x => x.Name).HasMaxLength(Limits.Name);
            e.Property(x => x.Summary).HasMaxLength(Limits.Summary);
            e.HasIndex(x => x.Slug).IsUnique();
        });
    }
}

/// <summary>Column lengths, shared with the API's validation so both say the same.</summary>
public static class Limits
{
    public const int Name = 100;
    public const int Slug = 80;
    public const int Summary = 300;
    public const int Description = 300;
    public const int Email = 256;
    public const int BodyHtml = 200_000;
}
