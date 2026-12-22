using Maranatha.Infrastructure;
using Maranatha.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection;

namespace Maranatha.Api.Setup;

/// <summary>
/// Identity wiring lives in the API rather than Infrastructure: AddIdentityApiEndpoints is part
/// of the ASP.NET Core shared framework, and the persistence layer should not depend on the web
/// stack. Same setup as Speranța.
/// </summary>
public static class IdentitySetup
{
    public const string AdminPolicy = "admin";

    /// <summary>The only password rule: at least this many characters, of any kind.</summary>
    public const int MinPasswordLength = 6;

    /// <summary>
    /// Persists Data Protection keys when a path is configured. The bearer tokens are protected
    /// with these keys; kept only in memory, every restart would sign everyone out.
    /// </summary>
    public static IServiceCollection AddMaranathaDataProtection(
        this IServiceCollection services, IConfiguration configuration)
    {
        var keyPath = configuration["DataProtection:KeyPath"];
        var protection = services.AddDataProtection().SetApplicationName("maranatha-api");

        if (!string.IsNullOrWhiteSpace(keyPath))
        {
            protection.PersistKeysToFileSystem(new DirectoryInfo(keyPath));
        }

        return services;
    }

    public static IServiceCollection AddMaranathaIdentity(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, p => p.RequireRole(AppRoles.Admin));

        services
            .AddIdentityApiEndpoints<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedEmail = false;

                // A minimum length and nothing else: no character classes.
                options.Password.RequiredLength = MinPasswordLength;
                options.Password.RequiredUniqueChars = 1;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireDigit = false;

                options.Lockout.MaxFailedAccessAttempts = 10;
            })
            .AddRoles<AppRole>()
            .AddEntityFrameworkStores<MaranathaDbContext>();

        services.AddScoped<Access>();
        return services;
    }

    /// <summary>Identity's messages for a refused password, in Romanian.</summary>
    public static string PasswordMessage(string code, string fallback) => code switch
    {
        "PasswordTooShort" => $"Parola trebuie să aibă cel puțin {MinPasswordLength} caractere.",
        "DuplicateEmail" or "DuplicateUserName" => "Există deja un cont cu această adresă de email.",
        "InvalidEmail" => "Adresa de email nu pare corectă.",
        _ => fallback,
    };
}
