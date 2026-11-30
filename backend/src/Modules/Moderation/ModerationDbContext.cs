using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Messaging;
using Platform.Persistence;

namespace Platform.Modules.Moderation;

/// <summary>
/// The database of the Moderation module: schema <c>moderation</c> (E15-04, ADR-0169). A sanction and a journal line
/// refer to the post, its author and the moderator only by their identifiers, with no foreign key to other schemas
/// (FR-ID-1). The outbox carries the events that tell the author.
/// </summary>
public sealed class ModerationDbContext(DbContextOptions<ModerationDbContext> options)
    : ModuleDbContext<ModerationDbContext>(options), IModuleDbContext
{
    /// <summary>The index that keeps one sanction of a kind holding on a post.</summary>
    public const string HoldingIndex = "ux_sanctions_post_id_kind_holding";

    /// <summary>The index that keeps one ban of a kind not lifted on an account.</summary>
    public const string BanIndex = "ux_bans_account_id_kind_not_lifted";

    public const int KindMaxLength = 32;

    public const int ReasonMaxLength = 64;

    public const int NoteMaxLength = 1000;

    public static string Schema => "moderation";

    public DbSet<Sanction> Sanctions => Set<Sanction>();

    public DbSet<JournalEntry> Journal => Set<JournalEntry>();

    public DbSet<Ban> Bans => Set<Ban>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        // The outbox of the sanction events: an event leaves only with the sanction and its journal line.
        modelBuilder.AddOutboxTables();
        modelBuilder.Entity<Sanction>(sanction =>
        {
            sanction.HasKey(s => s.Id);
            sanction.Property(s => s.Id).ValueGeneratedNever();
            sanction.Property(s => s.Kind).HasMaxLength(KindMaxLength);
            sanction.Property(s => s.Reason).HasMaxLength(ReasonMaxLength);
            sanction.Property(s => s.Note).HasMaxLength(NoteMaxLength);
            sanction.Ignore(s => s.Holds);
            // One sanction of a kind holds on a post: a second one, even from a parallel request, is refused.
            sanction.HasIndex(s => new { s.PostId, s.Kind }).IsUnique()
                .HasDatabaseName(HoldingIndex)
                .HasFilter("lifted_at IS NULL");
            // The posts every feed leaves out (ADR-0089), read on each feed request.
            sanction.HasIndex(s => new { s.Kind, s.PostId }).HasFilter("lifted_at IS NULL");
        });
        modelBuilder.Entity<JournalEntry>(entry =>
        {
            entry.ToTable("journal");
            entry.HasKey(e => e.Id);
            entry.Property(e => e.Id).UseIdentityAlwaysColumn();
            entry.Property(e => e.Action).HasConversion<string>().HasMaxLength(16);
            entry.Property(e => e.Kind).HasMaxLength(KindMaxLength);
            entry.Property(e => e.Reason).HasMaxLength(ReasonMaxLength);
            entry.Property(e => e.Note).HasMaxLength(NoteMaxLength);
            entry.HasIndex(e => new { e.PostId, e.Id });
            entry.HasIndex(e => new { e.AuthorAccountId, e.Id });
        });
        modelBuilder.Entity<Ban>(ban =>
        {
            ban.HasKey(b => b.Id);
            ban.Property(b => b.Id).ValueGeneratedNever();
            ban.Property(b => b.Kind).HasMaxLength(KindMaxLength);
            ban.Property(b => b.Reason).HasMaxLength(ReasonMaxLength);
            ban.Property(b => b.Note).HasMaxLength(NoteMaxLength);
            // One ban of a kind not lifted on an account: a new one replaces it; a parallel second one is refused.
            ban.HasIndex(b => new { b.AccountId, b.Kind }).IsUnique()
                .HasDatabaseName(BanIndex)
                .HasFilter("lifted_at IS NULL");
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class ModerationDesignTimeFactory : IDesignTimeDbContextFactory<ModerationDbContext>
{
    public ModerationDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ModerationDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<ModerationDbContext>(
            options, "Host=localhost;Database=design_time");
        return new ModerationDbContext(options.Options);
    }
}
