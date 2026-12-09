using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Messaging;
using Platform.Persistence;

namespace Platform.Modules.Comments;

/// <summary>
/// The database of the Comments module: schema <c>comments</c> (ADR-0048). A comment refers to its post and its author
/// only by their identifiers, with no foreign key to the schemas <c>posts</c> and <c>identity</c> (FR-ID-1).
/// </summary>
public sealed class CommentsDbContext(DbContextOptions<CommentsDbContext> options)
    : ModuleDbContext<CommentsDbContext>(options), IModuleDbContext
{
    /// <summary>The tree of a post in the order of its paths: every tree and branch read walks this index.</summary>
    public const string TreeIndex = "ix_comments_tree";

    /// <summary>One guest comment per outside message: it makes the import idempotent (ADR-0003).</summary>
    public const string SourceIndex = "ux_comments_source";

    /// <summary>The shown native comments by the time they were written: the widget of the day reads it (ADR-0105).</summary>
    public const string DayIndex = "ix_comments_day";

    /// <summary>A native comment has an author account; a guest one has none, but has a name and a source.</summary>
    public const string KindCheck = "ck_comments_kind";

    /// <summary>The longest channel and message identifiers of an outside source, as for posts.</summary>
    public const int SourceKeyMaxLength = 128;

    public const int GuestUrlMaxLength = 2048;

    /// <summary>The threads of the channel posts a platform post holds, for unlinking a channel (E19-18).</summary>
    public const string GuestThreadPostIndex = "ix_guest_threads_post";

    public static string Schema => "comments";

    public DbSet<Comment> Comments => Set<Comment>();

    /// <summary>When each account last opened the comments of each post (E09-08, ADR-0109).</summary>
    public DbSet<CommentVisit> Visits => Set<CommentVisit>();

    /// <summary>The pictures and videos attached to comments (E09-10, ADR-0139); they go with their comment.</summary>
    public DbSet<CommentAttachment> Attachments => Set<CommentAttachment>();

    /// <summary>The threads of channel posts in their discussion groups (ADR-0003, E19-04).</summary>
    public DbSet<GuestThread> GuestThreads => Set<GuestThread>();

    /// <summary>
    /// Saves the change; <c>false</c> when a comment it touches was deleted or hidden since it was read (ADR-0225), and
    /// then nothing is saved.
    /// </summary>
    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        // The outbox of the events the module publishes (ADR-0005, ADR-0092).
        modelBuilder.AddOutboxTables();
        modelBuilder.Entity<Comment>(comment =>
        {
            comment.ToTable(t => t.HasCheckConstraint(
                KindCheck,
                "(kind = 'Native' AND author_account_id IS NOT NULL AND guest_name IS NULL) OR "
                + "(kind = 'Guest' AND author_account_id IS NULL AND guest_name IS NOT NULL AND source_channel IS NOT NULL)"));
            comment.HasKey(c => c.Id);
            comment.Property(c => c.Id).ValueGeneratedNever();
            // A comment the antispam held is hidden from every read until a moderator decides (E15-08, ADR-0172); only
            // CommentModeration reads past the filter.
            // So is one a moderator hid with its thread (E15-04b, ADR-0225), until the sanction is lifted.
            comment.HasQueryFilter(c => c.HeldAt == null && c.HiddenAt == null);
            // A change by the author or the post's author that was read before a moderator's sanction is refused, not
            // written over it (TrySaveAsync).
            comment.Property(c => c.DeletedAt).IsConcurrencyToken();
            comment.Property(c => c.HiddenAt).IsConcurrencyToken();
            comment.Property(c => c.ModeratedText).HasMaxLength(CommentRules.MaxTextLength);
            // The byte collation: the order of the paths is the order of the tree, whatever the database's locale.
            comment.Property(c => c.Path).UseCollation("C");
            comment.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16);
            comment.Property(c => c.Text).HasMaxLength(CommentRules.MaxTextLength);
            comment.Property(c => c.GuestName).HasMaxLength(CommentRules.MaxGuestNameLength);
            comment.Property(c => c.GuestUrl).HasMaxLength(GuestUrlMaxLength);
            comment.Property(c => c.SourceChannel).HasMaxLength(SourceKeyMaxLength);
            comment.Property(c => c.SourceMessage).HasMaxLength(SourceKeyMaxLength);
            comment.Property(c => c.SourceUrl).HasMaxLength(GuestUrlMaxLength);
            comment.Ignore(c => c.Guest);
            comment.HasIndex(c => new { c.PostId, c.Path }).IsUnique().HasDatabaseName(TreeIndex);
            comment.HasIndex(c => new { c.SourceChannel, c.SourceMessage }).IsUnique()
                .HasDatabaseName(SourceIndex)
                .HasFilter("source_channel IS NOT NULL");
            comment.HasIndex(c => new { c.AuthorAccountId, c.CreatedAt });
            comment.HasIndex(c => c.CreatedAt).HasDatabaseName(DayIndex)
                .HasFilter("kind = 'Native' AND deleted_at IS NULL");
        });
        modelBuilder.Entity<GuestThread>(thread =>
        {
            thread.ToTable("guest_threads");
            // A message number is unique within its group (ADR-0003, Ф5): the second copy of the same message is refused.
            thread.HasKey(t => new { t.Group, t.CopyMessage });
            thread.Property(t => t.Group).HasMaxLength(SourceKeyMaxLength);
            thread.Property(t => t.CopyMessage).HasMaxLength(SourceKeyMaxLength);
            thread.Property(t => t.Channel).HasMaxLength(SourceKeyMaxLength);
            thread.Property(t => t.ChannelMessage).HasMaxLength(SourceKeyMaxLength);
            thread.HasIndex(t => t.PostId).HasDatabaseName(GuestThreadPostIndex);
        });
        modelBuilder.Entity<CommentAttachment>(attachment =>
        {
            attachment.ToTable("comment_attachments");
            attachment.HasKey(a => new { a.CommentId, a.Position });
            attachment.Property(a => a.Kind).HasConversion<string>().HasMaxLength(16);
            attachment.HasOne<Comment>().WithMany().HasForeignKey(a => a.CommentId).OnDelete(DeleteBehavior.Cascade);
        });
        // The visit endpoint writes the row with ON CONFLICT on this key (CommentVisitEndpoints).
        modelBuilder.Entity<CommentVisit>(visit =>
        {
            visit.ToTable("comment_visits");
            visit.HasKey(v => new { v.AccountId, v.PostId });
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class CommentsDesignTimeFactory : IDesignTimeDbContextFactory<CommentsDbContext>
{
    public CommentsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CommentsDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<CommentsDbContext>(
            options, "Host=localhost;Database=design_time");
        return new CommentsDbContext(options.Options);
    }
}
