using Microsoft.EntityFrameworkCore;

namespace Maranatha.Infrastructure;

public class MaranathaDbContext(DbContextOptions<MaranathaDbContext> options) : DbContext(options)
{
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
    }
}
