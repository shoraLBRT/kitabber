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

    /// <summary>The index that keeps one pending item of the review queue on a content (E15-08, ADR-0172).</summary>
    public const string PendingReviewIndex = "ux_review_items_content_pending";

    /// <summary>The index that keeps one sanction of a kind on a comment while it holds (E15-04b, ADR-0225).</summary>
    public const string HoldingCommentIndex = "ux_sanctions_comment_id_kind_holding";

    public const int KindMaxLength = 32;

    /// <summary>The one appeal of a sanction or a ban (E15-21, ADR-0192): a second one is refused.</summary>
    public const string AppealSubjectIndex = "ux_appeals_subject_id";

    public const int ReasonMaxLength = 64;

    public const int NoteMaxLength = 1000;

    /// <summary>The longest name of who asked for a legal block (ADR-0191).</summary>
    public const int AuthorityMaxLength = 200;

    /// <summary>The longest reference to the document of a legal block (ADR-0191).</summary>
    public const int DocumentMaxLength = 500;

    public static string Schema => "moderation";

    public DbSet<Sanction> Sanctions => Set<Sanction>();

    public DbSet<JournalEntry> Journal => Set<JournalEntry>();

    public DbSet<Ban> Bans => Set<Ban>();

    public DbSet<Appeal> Appeals => Set<Appeal>();

    public DbSet<SpamListEntry> SpamListEntries => Set<SpamListEntry>();

    public DbSet<SpamListSetting> SpamListSettings => Set<SpamListSetting>();

    public DbSet<SpamFingerprint> SpamFingerprints => Set<SpamFingerprint>();

    public DbSet<ReviewItem> ReviewItems => Set<ReviewItem>();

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
            sanction.Property(s => s.Authority).HasMaxLength(AuthorityMaxLength);
            sanction.Property(s => s.Document).HasMaxLength(DocumentMaxLength);
            sanction.Ignore(s => s.Holds);
            // One sanction of a kind holds on a post: a second one, even from a parallel request, is refused.
            sanction.HasIndex(s => new { s.PostId, s.Kind }).IsUnique()
                .HasDatabaseName(HoldingIndex)
                .HasFilter("lifted_at IS NULL AND comment_id IS NULL");
            // The same on a comment (ADR-0225), and the sanctions on the comments of a post, read with its page.
            sanction.HasIndex(s => new { s.CommentId, s.Kind }).IsUnique()
                .HasDatabaseName(HoldingCommentIndex)
                .HasFilter("lifted_at IS NULL AND comment_id IS NOT NULL");
            sanction.HasIndex(s => new { s.PostId, s.AppliedAt })
                .HasFilter("lifted_at IS NULL AND comment_id IS NOT NULL");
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
            entry.Property(e => e.Authority).HasMaxLength(AuthorityMaxLength);
            entry.Property(e => e.Document).HasMaxLength(DocumentMaxLength);
            entry.HasIndex(e => new { e.PostId, e.Id });
            entry.HasIndex(e => new { e.AuthorAccountId, e.Id });
            entry.HasIndex(e => new { e.TopicId, e.Id });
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
        modelBuilder.Entity<Appeal>(appeal =>
        {
            appeal.HasKey(a => a.Id);
            appeal.Property(a => a.Id).ValueGeneratedNever();
            appeal.Property(a => a.Subject).HasMaxLength(16);
            appeal.Property(a => a.Kind).HasMaxLength(KindMaxLength);
            appeal.Property(a => a.Reason).HasMaxLength(ReasonMaxLength);
            appeal.Property(a => a.Text).HasMaxLength(NoteMaxLength);
            appeal.Property(a => a.Outcome).HasMaxLength(16);
            appeal.Property(a => a.Answer).HasMaxLength(NoteMaxLength);
            appeal.HasIndex(a => a.SubjectId).IsUnique().HasDatabaseName(AppealSubjectIndex);
            // The queue of the appeals that wait, oldest first.
            appeal.HasIndex(a => a.FiledAt).HasFilter("decided_at IS NULL");
        });
        OnAntispamCreating(modelBuilder);
    }

    // The lists, the fingerprints and the review queue of the antispam (E15-08, ADR-0172).
    private static void OnAntispamCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SpamListEntry>(entry =>
        {
            entry.ToTable("spam_list_entries");
            entry.HasKey(e => e.Id);
            entry.Property(e => e.Id).ValueGeneratedNever();
            entry.Property(e => e.List).HasMaxLength(16);
            entry.Property(e => e.Value).HasMaxLength(SpamText.EntryMaxLength);
            entry.Property(e => e.Normalized).HasMaxLength(SpamText.EntryMaxLength + 64);
            entry.HasIndex(e => new { e.List, e.Normalized }).IsUnique();
        });
        modelBuilder.Entity<SpamListSetting>(setting =>
        {
            setting.ToTable("spam_list_settings");
            setting.HasKey(s => s.List);
            setting.Property(s => s.List).HasMaxLength(16);
            setting.Property(s => s.Action).HasMaxLength(16);
        });
        modelBuilder.Entity<SpamFingerprint>(fingerprint =>
        {
            fingerprint.ToTable("spam_fingerprints");
            fingerprint.HasKey(f => f.Id);
            fingerprint.Property(f => f.Id).UseIdentityAlwaysColumn();
            fingerprint.Property(f => f.Hash).HasMaxLength(64);
            fingerprint.Property(f => f.ContentKind).HasMaxLength(16);
            // A check reads the same text within the window; a write deletes what is older and the content's own.
            fingerprint.HasIndex(f => new { f.Hash, f.At });
            fingerprint.HasIndex(f => f.At);
            fingerprint.HasIndex(f => new { f.ContentKind, f.ContentId });
        });
        modelBuilder.Entity<ReviewItem>(item =>
        {
            item.ToTable("review_items");
            item.HasKey(i => i.Id);
            item.Property(i => i.Id).ValueGeneratedNever();
            item.Property(i => i.ContentKind).HasMaxLength(16);
            item.Property(i => i.Excerpt).HasMaxLength(ReviewItem.ExcerptMaxLength);
            item.Property(i => i.Status).HasMaxLength(16);
            // One pending item on a content: a newer verdict refreshes it.
            item.HasIndex(i => new { i.ContentKind, i.ContentId }).IsUnique()
                .HasDatabaseName(PendingReviewIndex)
                .HasFilter("status = 'pending'");
            // The queue in its order, and the pending posts every feed leaves out.
            item.HasIndex(i => new { i.Status, i.CreatedAt });
            item.HasIndex(i => new { i.ContentKind, i.Status, i.ContentId });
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
