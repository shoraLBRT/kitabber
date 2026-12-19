using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Messaging;
using Platform.Persistence;

namespace Platform.Modules.Achievements;

/// <summary>
/// The database of the Achievements module: schema <c>achievements</c> (ADR-0260). The rules are rows of
/// <see cref="Achievements"/>; a contribution and an earned mark refer to their account and subject only by
/// identifiers, with no foreign key to other schemas (FR-ID-1).
/// </summary>
public sealed class AchievementsDbContext(DbContextOptions<AchievementsDbContext> options)
    : ModuleDbContext<AchievementsDbContext>(options), IModuleDbContext
{
    /// <summary>The primary key of the rules: a second rule with the same key breaks it.</summary>
    public const string RuleKeyConstraint = "pk_achievements";

    public static string Schema => "achievements";

    public DbSet<Achievement> Achievements => Set<Achievement>();

    public DbSet<Contribution> Contributions => Set<Contribution>();

    public DbSet<AccountAchievement> Awards => Set<AccountAchievement>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        // The inbox of the module's consumers (ADR-0005): a repeated event is not handled twice.
        modelBuilder.AddOutboxTables();
        modelBuilder.Entity<Achievement>(rule =>
        {
            rule.HasKey(a => a.Key);
            rule.Property(a => a.Key).HasMaxLength(Achievement.KeyMaxLength);
            rule.Property(a => a.Title).HasMaxLength(Achievement.TitleMaxLength);
            rule.Property(a => a.Description).HasMaxLength(Achievement.DescriptionMaxLength);
            rule.Property(a => a.Metric).HasConversion<string>().HasMaxLength(40);
            rule.ToTable(t => t.HasCheckConstraint("ck_achievements_threshold", "threshold >= 1"));
            rule.HasData(Achievement.Defaults);
        });
        modelBuilder.Entity<Contribution>(contribution =>
        {
            // One subject counts once (ADR-0260): the key refuses a second row for the same post, comment or subscriber.
            contribution.HasKey(c => new { c.AccountId, c.Metric, c.SubjectId });
            contribution.Property(c => c.Metric).HasConversion<string>().HasMaxLength(40);
        });
        modelBuilder.Entity<AccountAchievement>(award =>
        {
            // One achievement once per account (ADR-0260).
            award.HasKey(w => new { w.AccountId, w.AchievementKey });
            award.Property(w => w.AchievementKey).HasMaxLength(Achievement.KeyMaxLength);
            award.HasOne<Achievement>().WithMany().HasForeignKey(w => w.AchievementKey).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class AchievementsDesignTimeFactory : IDesignTimeDbContextFactory<AchievementsDbContext>
{
    public AchievementsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AchievementsDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<AchievementsDbContext>(
            options, "Host=localhost;Database=design_time");
        return new AchievementsDbContext(options.Options);
    }
}
