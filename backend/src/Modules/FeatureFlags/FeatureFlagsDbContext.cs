using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Persistence;

namespace Platform.Modules.FeatureFlags;

/// <summary>The database of the FeatureFlags module: schema <c>feature_flags</c> (ADR-0125).</summary>
public sealed class FeatureFlagsDbContext(DbContextOptions<FeatureFlagsDbContext> options)
    : ModuleDbContext<FeatureFlagsDbContext>(options), IModuleDbContext
{
    public static string Schema => "feature_flags";

    public DbSet<FeatureFlag> Flags => Set<FeatureFlag>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<FeatureFlag>(flag =>
        {
            flag.ToTable("flags");
            flag.HasKey(f => f.Name);
            flag.Property(f => f.Name).HasMaxLength(64);
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class FeatureFlagsDesignTimeFactory : IDesignTimeDbContextFactory<FeatureFlagsDbContext>
{
    public FeatureFlagsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<FeatureFlagsDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<FeatureFlagsDbContext>(
            options, "Host=localhost;Database=design_time");
        return new FeatureFlagsDbContext(options.Options);
    }
}
