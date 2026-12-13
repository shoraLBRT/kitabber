using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Messaging;
using Platform.Modules.Posts.Contracts;
using Platform.Modules.Posts.Telegram;
using Platform.Persistence;

namespace Platform.Modules.Posts;

/// <summary>
/// The database of the Posts module: schema <c>posts</c> (ADR-0029). A post refers to its author and its blog only by
/// their identifiers, with no foreign key to the schemas <c>identity</c> and <c>blogs</c> (FR-ID-1, ADR-0025). Deleted
/// posts stay in the table and are left out of every query.
/// </summary>
public sealed class PostsDbContext(DbContextOptions<PostsDbContext> options)
    : ModuleDbContext<PostsDbContext>(options), IModuleDbContext
{
    /// <summary>One post per message of an external channel: it makes the import idempotent (ADR-0003).</summary>
    public const string SourceIndex = "ux_posts_source";

    /// <summary>The fresh feed: published posts by publication time and id, newest first (ADR-0043).</summary>
    public const string FreshFeedIndex = "ix_posts_fresh_feed";

    /// <summary>The longest channel and message identifiers of an external source.</summary>
    public const int SourceKeyMaxLength = 128;

    public const int SourceUrlMaxLength = 2048;

    /// <summary>One repost of a post per person (E10-08, ADR-0117).</summary>
    public const string RepostIndex = "ux_posts_repost";

    public static string Schema => "posts";

    public DbSet<Post> Posts => Set<Post>();

    /// <summary>
    /// The versions of the published content of posts (E07-09, ADR-0156): one row per post and number. A post is never
    /// deleted for good (deleting is soft), so its versions stay with it and are hidden with it.
    /// </summary>
    public DbSet<PostVersion> PostVersions => Set<PostVersion>();

    /// <summary>The invitations to be a co-author that wait for an answer (E07-13, ADR-0232): at most one per post.</summary>
    public DbSet<CoAuthorInvitation> CoAuthorInvitations => Set<CoAuthorInvitation>();

    /// <summary>The posts of a co-author in their blog, newest first (E07-13, ADR-0232).</summary>
    public const string CoAuthorFeedIndex = "ix_posts_co_author_feed";

    /// <summary>One number per version of a post (E07-09, ADR-0156).</summary>
    public const string PostVersionIndex = "ux_post_versions_post_number";

    /// <summary>Who opened a post or saw its card in a period (ADR-0071): one row per post, kind, viewer and day.</summary>
    public DbSet<PostViewMark> ViewMarks => Set<PostViewMark>();

    /// <summary>The posts each signed-in person opened, the last opening of each (E08-10, ADR-0195).</summary>
    public DbSet<ViewedPost> ViewedPosts => Set<ViewedPost>();

    /// <summary>The index of the feed «Просмотренные»: a person's openings, the latest first.</summary>
    public const string ViewedFeedIndex = "ix_viewed_posts_account_feed";

    /// <summary>The secret of each day that turns a guest's address into a pseudonym (ADR-0071).</summary>
    public DbSet<ViewSalt> ViewSalts => Set<ViewSalt>();

    /// <summary>The hotness of published posts, the order of the popular feed (ADR-0086).</summary>
    public DbSet<PostHotness> Hotness => Set<PostHotness>();

    /// <summary>The coefficients every stored score was computed with: one row (ADR-0086).</summary>
    public DbSet<HotnessFormulaState> HotnessFormula => Set<HotnessFormulaState>();

    /// <summary>The places of the rating of blogs the last pass gave (E14-04, ADR-0206).</summary>
    public DbSet<BlogRatingRow> BlogRatings => Set<BlogRatingRow>();

    /// <summary>The imports of channels' histories (E19-07, ADR-0241): one row per run.</summary>
    public DbSet<TelegramImport> TelegramImports => Set<TelegramImport>();

    /// <summary>What became of each post of the channel in an import: the report.</summary>
    public DbSet<TelegramImportItem> TelegramImportItems => Set<TelegramImportItem>();

    /// <summary>The messages of uploaded Telegram Desktop exports waiting to be carried over (E19-08, ADR-0253).</summary>
    public DbSet<TelegramArchiveMessage> TelegramArchiveMessages => Set<TelegramArchiveMessage>();

    /// <summary>The new posts of linked channels on their way to the platform (E19-09, ADR-0242).</summary>
    public DbSet<TelegramRelay> TelegramRelays => Set<TelegramRelay>();

    /// <summary>The announcements of posts in the authors' channels (E19-19, ADR-0257).</summary>
    public DbSet<TelegramAnnouncement> TelegramAnnouncements => Set<TelegramAnnouncement>();

    public DbSet<TelegramPostSync> TelegramPostSyncs => Set<TelegramPostSync>();

    /// <summary>The automatic summaries of posts and the authors' switches (E17-11, ADR-0271).</summary>
    public DbSet<AutoSummary> PostSummaries => Set<AutoSummary>();

    /// <summary>The readings of posts aloud and the authors' switches (E17-12, ADR-0272).</summary>
    public DbSet<PostAudio> PostAudios => Set<PostAudio>();

    /// <summary>One running import per channel.</summary>
    public const string RunningImportIndex = "ux_telegram_imports_running";

    /// <summary>The popular feed: scores, highest first, the id breaking ties (ADR-0086).</summary>
    public const string PopularFeedIndex = "ix_post_hotness_popular_feed";

    public const int HotnessFormulaMaxLength = 128;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        // The outbox of the post events (ADR-0094): an event leaves only with the change it announces.
        modelBuilder.AddOutboxTables();
        modelBuilder.Entity<Post>(post =>
        {
            post.HasKey(p => p.Id);
            post.Property(p => p.Id).ValueGeneratedNever();
            post.Property(p => p.Body).HasColumnType("jsonb");
            post.Property(p => p.Status).HasConversion<string>().HasMaxLength(16);
            post.Property(p => p.Origin).HasConversion<string>().HasMaxLength(16);
            post.Property(p => p.SourceChannel).HasMaxLength(SourceKeyMaxLength);
            post.Property(p => p.SourceMessage).HasMaxLength(SourceKeyMaxLength);
            post.Property(p => p.SourceUrl).HasMaxLength(SourceUrlMaxLength);
            post.Property(p => p.ModerationWarning).HasMaxLength(ModerationWarnings.MaxLength);
            post.Property(p => p.RepostText).HasMaxLength(PostRules.RepostTextMaxLength);
            post.Property(p => p.CommentPolicy).HasConversion<string>().HasMaxLength(16)
                .HasDefaultValue(PostCommentPolicy.Everyone);
            // Two edits made from one revision race: the later save finds the row changed (ADR-0131).
            post.Property(p => p.Revision).HasDefaultValue(1).IsConcurrencyToken();
            post.Ignore(p => p.IsDeleted);
            post.Ignore(p => p.IsHeldByModeration);
            post.Ignore(p => p.IsRepost);
            post.Ignore(p => p.Source);
            post.HasQueryFilter(p => p.DeletedAt == null);
            post.HasIndex(p => new { p.Origin, p.SourceChannel, p.SourceMessage }).IsUnique()
                .HasDatabaseName(SourceIndex)
                .HasFilter("source_channel IS NOT NULL");
            post.HasIndex(p => new { p.AuthorAccountId, p.RepostOfPostId }).IsUnique()
                .HasDatabaseName(RepostIndex)
                .HasFilter("repost_of_post_id IS NOT NULL AND deleted_at IS NULL");
            post.HasIndex(p => new { p.RepostOfPostId, p.PublishedAt }).HasFilter("repost_of_post_id IS NOT NULL");
            // The replies of a post (E07-10, ADR-0163), newest first.
            post.HasIndex(p => new { p.ReplyToPostId, p.PublishedAt }).HasFilter("reply_to_post_id IS NOT NULL");
            post.HasIndex(p => new { p.BlogId, p.PublishedAt });
            post.HasIndex(p => new { p.CoAuthorAccountId, p.PublishedAt, p.Id })
                .IsDescending(false, true, true)
                .HasDatabaseName(CoAuthorFeedIndex)
                .HasFilter("co_author_account_id IS NOT NULL");
            // The feed of a tag (E11-08, ADR-0120): which published posts carry it.
            post.HasIndex(p => p.Tags).HasMethod("gin").HasFilter("status = 'Published' AND deleted_at IS NULL");
            post.HasIndex(p => new { p.AuthorAccountId, p.CreatedAt });
            // The materials of the platform (E07-14, ADR-0194), newest mark first, and the post pinned on the main feeds.
            post.HasIndex(p => p.EditorialAt).IsDescending().HasFilter("editorial_at IS NOT NULL");
            post.HasIndex(p => p.HomePinnedAt).HasFilter("home_pinned_at IS NOT NULL");
            // The posts under a moderation warning (E15-06, ADR-0198), newest warning first.
            post.HasIndex(p => p.ModerationWarnedAt).IsDescending().HasFilter("moderation_warned_at IS NOT NULL");
            post.HasIndex(p => new { p.PublishedAt, p.Id }).IsDescending()
                .HasDatabaseName(FreshFeedIndex)
                .HasFilter("status = 'Published' AND deleted_at IS NULL");
        });
        modelBuilder.Entity<PostVersion>(version =>
        {
            version.ToTable("post_versions");
            version.HasKey(v => v.Id);
            version.Property(v => v.Id).ValueGeneratedNever();
            version.Property(v => v.Body).HasColumnType("jsonb");
            version.Property(v => v.Kind).HasConversion<string>().HasMaxLength(16);
            version.Property(v => v.CommentPolicy).HasConversion<string>().HasMaxLength(16);
            version.HasIndex(v => new { v.PostId, v.Number }).IsUnique().HasDatabaseName(PostVersionIndex);
        });
        modelBuilder.Entity<TelegramImport>(import =>
        {
            import.ToTable("telegram_imports");
            import.HasKey(i => i.Id);
            import.Property(i => i.Id).ValueGeneratedNever();
            import.Property(i => i.Channel).HasMaxLength(SourceKeyMaxLength);
            import.Property(i => i.Status).HasConversion<string>().HasMaxLength(16);
            import.Property(i => i.StopReason).HasConversion<string>().HasMaxLength(16);
            import.Property(i => i.CommentsFailure).HasConversion<string>().HasMaxLength(16);
            import.Property(i => i.Source).HasConversion<string>().HasMaxLength(16).HasDefaultValue(TelegramImportSource.Gateway);
            import.Property(i => i.PendingPage).HasColumnType("jsonb");
            import.Property(i => i.Revision).IsConcurrencyToken();
            import.Ignore(i => i.ChannelId);
            import.Ignore(i => i.Progress);
            import.Ignore(i => i.Choices);
            import.HasIndex(i => i.Channel).IsUnique().HasFilter("status = 'Running'").HasDatabaseName(RunningImportIndex);
            import.HasIndex(i => new { i.Channel, i.StartedAt });
            import.HasIndex(i => i.AccountId);
            import.HasIndex(i => i.RequestId);
        });
        modelBuilder.Entity<TelegramImportItem>(item =>
        {
            item.ToTable("telegram_import_items");
            item.HasKey(i => new { i.ImportId, i.Message });
            item.Property(i => i.Outcome).HasConversion<string>().HasMaxLength(16);
            item.Property(i => i.Reason).HasConversion<string>().HasMaxLength(16);
            item.Property(i => i.Url).HasMaxLength(SourceUrlMaxLength);
            item.HasOne<TelegramImport>().WithMany().HasForeignKey(i => i.ImportId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<TelegramArchiveMessage>(message =>
        {
            message.ToTable("telegram_archive_messages");
            message.HasKey(m => new { m.ImportId, m.Message });
            message.Property(m => m.Body).HasColumnType("jsonb");
            message.HasOne<TelegramImport>().WithMany().HasForeignKey(m => m.ImportId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<TelegramRelay>(relay =>
        {
            relay.ToTable("telegram_relays");
            relay.HasKey(r => r.Id);
            relay.Property(r => r.Id).ValueGeneratedNever();
            relay.Property(r => r.Channel).HasMaxLength(SourceKeyMaxLength);
            relay.Property(r => r.AlbumId).HasMaxLength(SourceKeyMaxLength);
            relay.Property(r => r.Mode).HasConversion<string>().HasMaxLength(16);
            relay.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
            relay.Property(r => r.Reason).HasConversion<string>().HasMaxLength(16);
            relay.Property(r => r.Parts).HasColumnType("jsonb");
            relay.Property(r => r.Revision).IsConcurrencyToken();
            relay.Ignore(r => r.Messages);
            // One row per post of a channel; the parts of an album come together in one row.
            relay.HasIndex(r => new { r.Channel, r.Message }).IsUnique();
            relay.HasIndex(r => new { r.Channel, r.AlbumId }).IsUnique().HasFilter("album_id IS NOT NULL");
            relay.HasIndex(r => new { r.Status, r.DueAt });
            relay.HasIndex(r => r.AccountId);
        });
        modelBuilder.Entity<TelegramAnnouncement>(announcement =>
        {
            announcement.ToTable("telegram_announcements");
            announcement.HasKey(a => a.Id);
            announcement.Property(a => a.Id).ValueGeneratedNever();
            announcement.Property(a => a.Channel).HasMaxLength(SourceKeyMaxLength);
            announcement.Property(a => a.Status).HasConversion<string>().HasMaxLength(16);
            announcement.Property(a => a.Failure).HasConversion<string>().HasMaxLength(16);
            // A post is announced in a channel once; the relay looks the bot's messages up by their number.
            announcement.HasIndex(a => new { a.PostId, a.Channel }).IsUnique();
            announcement.HasIndex(a => new { a.Channel, a.MessageId }).HasFilter("message_id IS NOT NULL");
            announcement.HasIndex(a => a.AccountId);
            announcement.HasOne<Post>().WithMany().HasForeignKey(a => a.PostId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AutoSummary>(summary =>
        {
            summary.ToTable("post_summaries");
            summary.HasKey(s => s.PostId);
            summary.Property(s => s.PostId).ValueGeneratedNever();
            summary.Property(s => s.Status).HasConversion<string>().HasMaxLength(16);
            summary.Property(s => s.SourceHash).HasMaxLength(64);
            summary.Property(s => s.Text).HasMaxLength(PostSummaryRules.MaxLength + 1);
            summary.Property(s => s.Provider).HasMaxLength(64);
            summary.Property(s => s.Version).IsConcurrencyToken();
            // The pass takes the due ones; the budget counts the attempts of the last hour.
            summary.HasIndex(s => new { s.Status, s.DueAt });
            summary.HasIndex(s => s.LastAttemptAt).HasFilter("last_attempt_at IS NOT NULL");
            summary.HasOne<Post>().WithMany().HasForeignKey(s => s.PostId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PostAudio>(audio =>
        {
            audio.ToTable("post_audio");
            audio.HasKey(a => a.PostId);
            audio.Property(a => a.PostId).ValueGeneratedNever();
            audio.Property(a => a.Status).HasConversion<string>().HasMaxLength(16);
            audio.Property(a => a.SourceHash).HasMaxLength(64);
            audio.Property(a => a.Provider).HasMaxLength(64);
            audio.Property(a => a.Voice).HasMaxLength(PostAudioSettings.VoiceMaxLength);
            audio.Property(a => a.Version).IsConcurrencyToken();
            // The pass takes the due ones; the budget counts the attempts of the last hour; the cleanup asks by file.
            audio.HasIndex(a => new { a.Status, a.DueAt });
            audio.HasIndex(a => a.LastAttemptAt).HasFilter("last_attempt_at IS NOT NULL");
            audio.HasIndex(a => a.MediaId).HasFilter("media_id IS NOT NULL");
            audio.HasOne<Post>().WithMany().HasForeignKey(a => a.PostId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<TelegramPostSync>(sync =>
        {
            sync.ToTable("telegram_post_syncs");
            sync.HasKey(s => s.PostId);
            sync.Property(s => s.PostId).ValueGeneratedNever();
            sync.Property(s => s.Channel).HasMaxLength(SourceKeyMaxLength);
            sync.Property(s => s.AlbumId).HasMaxLength(SourceKeyMaxLength);
            sync.Property(s => s.Parts).HasColumnType("jsonb");
            sync.Property(s => s.SyncedHash).HasMaxLength(64);
            sync.Property(s => s.OfferedBody).HasColumnType("jsonb");
            sync.Property(s => s.Revision).IsConcurrencyToken();
            sync.Ignore(s => s.Messages);
            sync.Ignore(s => s.HasOffer);
            sync.HasIndex(s => new { s.Channel, s.Message }).IsUnique();
            sync.HasIndex(s => new { s.Channel, s.AlbumId }).IsUnique().HasFilter("album_id IS NOT NULL");
            sync.HasIndex(s => s.AccountId);
            sync.HasOne<Post>().WithOne().HasForeignKey<TelegramPostSync>(s => s.PostId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CoAuthorInvitation>(invitation =>
        {
            invitation.ToTable("co_author_invitations");
            invitation.HasKey(i => i.PostId);
            invitation.Property(i => i.PostId).ValueGeneratedNever();
            invitation.HasIndex(i => i.AccountId);
        });
        modelBuilder.Entity<PostViewMark>(mark =>
        {
            mark.ToTable("post_views");
            mark.HasKey(m => new { m.PostId, m.Kind, m.Viewer, m.PeriodStart });
            mark.Property(m => m.Kind).HasConversion<string>().HasMaxLength(16);
            mark.Property(m => m.Viewer).HasMaxLength(ViewRules.ViewerMaxLength);
            mark.HasIndex(m => m.PeriodStart);
        });
        modelBuilder.Entity<ViewedPost>(viewed =>
        {
            viewed.ToTable("viewed_posts");
            viewed.HasKey(v => new { v.AccountId, v.PostId });
            viewed.HasIndex(v => new { v.AccountId, v.ViewedAt, v.PostId })
                .IsDescending(false, true, true)
                .HasDatabaseName(ViewedFeedIndex);
            viewed.HasIndex(v => v.ViewedAt);
        });
        modelBuilder.Entity<ViewSalt>(salt =>
        {
            salt.ToTable("view_salts");
            salt.HasKey(s => s.PeriodStart);
            salt.Property(s => s.PeriodStart).ValueGeneratedNever();
        });
        modelBuilder.Entity<PostHotness>(hotness =>
        {
            hotness.ToTable("post_hotness");
            hotness.HasKey(h => h.PostId);
            hotness.Property(h => h.PostId).ValueGeneratedNever();
            hotness.Property(h => h.Formula).HasMaxLength(HotnessFormulaMaxLength);
            hotness.Ignore(h => h.Inputs);
            hotness.HasIndex(h => new { h.Score, h.PostId }).IsDescending().HasDatabaseName(PopularFeedIndex);
        });
        modelBuilder.Entity<BlogRatingRow>(rating =>
        {
            rating.ToTable("blog_ratings");
            rating.HasKey(r => new { r.Period, r.Place });
            rating.Property(r => r.Period).HasMaxLength(BlogRatingPeriods.NameMaxLength);
            rating.Property(r => r.Place).ValueGeneratedNever();
        });
        modelBuilder.Entity<HotnessFormulaState>(state =>
        {
            state.ToTable("hotness_formula");
            state.HasKey(s => s.Id);
            state.Property(s => s.Id).ValueGeneratedNever();
            state.Property(s => s.Formula).HasMaxLength(HotnessFormulaMaxLength);
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class PostsDesignTimeFactory : IDesignTimeDbContextFactory<PostsDbContext>
{
    public PostsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PostsDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<PostsDbContext>(
            options, "Host=localhost;Database=design_time");
        return new PostsDbContext(options.Options);
    }
}
