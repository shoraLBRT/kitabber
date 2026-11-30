using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Persistence;

namespace Platform.Modules.Pages;

/// <summary>The database of the Pages module: schema <c>pages</c> (ADR-0178).</summary>
public sealed class PagesDbContext(DbContextOptions<PagesDbContext> options)
    : ModuleDbContext<PagesDbContext>(options), IModuleDbContext
{
    public static string Schema => "pages";

    public DbSet<StaticPageRevision> Revisions => Set<StaticPageRevision>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<StaticPageRevision>(revision =>
        {
            revision.ToTable("revisions");
            revision.HasKey(r => new { r.Slug, r.Number });
            revision.Property(r => r.Slug).HasMaxLength(32);
            revision.Property(r => r.Title).HasMaxLength(StaticPageRevision.TitleMaxLength);
            revision.Property(r => r.Body).HasMaxLength(StaticPageRevision.BodyMaxLength);
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class PagesDesignTimeFactory : IDesignTimeDbContextFactory<PagesDbContext>
{
    public PagesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PagesDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<PagesDbContext>(
            options, "Host=localhost;Database=design_time");
        return new PagesDbContext(options.Options);
    }
}
