using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Messaging;
using Platform.Modules.Notifications.Mails;
using Platform.Modules.Notifications.Push;
using Platform.Modules.Notifications.Settings;
using Platform.Modules.Notifications.Threads;
using Platform.Persistence;

namespace Platform.Modules.Notifications;

/// <summary>
/// The database of the Notifications module: schema <c>notifications</c> (ADR-0092). A notification refers to people,
/// posts, comments and blogs only by their identifiers, with no foreign key to another schema (FR-ID-1).
/// </summary>
public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options)
    : ModuleDbContext<NotificationsDbContext>(options), IModuleDbContext
{
    /// <summary>One notification per recipient and action: a repeated event adds nothing (ADR-0092).</summary>
    public const string SourceIndex = "ux_notifications_source";

    /// <summary>The recipient's notifications, newest first: the feed of E12-02 walks it.</summary>
    public const string FeedIndex = "ix_notifications_feed";

    /// <summary>The recipient's notifications by their row: the grouped feed and the counter of E12-03 walk it.</summary>
    public const string GroupIndex = "ix_notifications_group";

    public const int SourceKeyMaxLength = 128;

    public const int GroupKeyMaxLength = 96;

    /// <summary>
    /// The row of a notification (E12-03, ADR-0122), a stored generated column: one row for the reactions to a post or
    /// to a comment, for the reposts of a post, for the comments under a post and for the new subscribers of a blog;
    /// every other notification is a row of its own, by its id. A new grouped type is a new branch here and a
    /// migration.
    /// </summary>
    public const string GroupKeySql =
        "CASE type"
        + " WHEN 'Reaction' THEN 'reaction:' || coalesce(post_id::text, '') || ':' || coalesce(comment_id::text, '')"
        + " WHEN 'Repost' THEN 'repost:' || coalesce(post_id::text, '')"
        + " WHEN 'PostComment' THEN 'post_comment:' || coalesce(post_id::text, '')"
        + " WHEN 'NewSubscriber' THEN 'new_subscriber:' || coalesce(blog_id::text, '')"
        + " ELSE id::text END";

    public const int ReactionKindMaxLength = 32;

    public const int ReasonMaxLength = 200;

    public const int RuleMaxLength = 32;

    /// <summary>As long as the name of a rule may be (the Achievements module, ADR-0260).</summary>
    public const int AchievementMaxLength = 100;

    public const int ReasonNoteMaxLength = 1000;

    public static string Schema => "notifications";

    public DbSet<Notification> Notifications => Set<Notification>();

    /// <summary>The browsers that take push (E12-06, ADR-0200).</summary>
    public DbSet<WebPushSubscription> PushSubscriptions => Set<WebPushSubscription>();

    /// <summary>The checkboxes of the settings people touched (E12-05, ADR-0212).</summary>
    public DbSet<NotificationChoice> Choices => Set<NotificationChoice>();

    /// <summary>The notifications waiting for a mail (E12-07, ADR-0213).</summary>
    public DbSet<WaitingMail> WaitingMails => Set<WaitingMail>();

    /// <summary>When the last letters to an account were written (E12-07, ADR-0213).</summary>
    public DbSet<MailState> MailStates => Set<MailState>();

    /// <summary>The threads people unsubscribed from (E12-08, ADR-0214).</summary>
    public DbSet<MutedThread> MutedThreads => Set<MutedThread>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        // The inbox of the consumers (ADR-0005): a repeated event is not handled twice.
        modelBuilder.AddOutboxTables();
        modelBuilder.Entity<Notification>(notification =>
        {
            notification.HasKey(n => n.Id);
            notification.Property(n => n.Id).ValueGeneratedNever();
            notification.Property(n => n.Type).HasConversion<string>().HasMaxLength(32);
            // The notifications kept before E12-05 are all on the site; the sentinel lets false through to the insert.
            notification.Property(n => n.OnSite).HasDefaultValue(true).HasSentinel(true);
            notification.Property(n => n.SourceKey).HasMaxLength(SourceKeyMaxLength);
            notification.Property(n => n.ReactionKind).HasMaxLength(ReactionKindMaxLength);
            notification.Property(n => n.Sanction).HasMaxLength(ReactionKindMaxLength);
            notification.Property(n => n.Reason).HasMaxLength(ReasonMaxLength);
            notification.Property(n => n.Rule).HasMaxLength(RuleMaxLength);
            notification.Property(n => n.Achievement).HasMaxLength(AchievementMaxLength);
            notification.Property(n => n.ReasonNote).HasMaxLength(ReasonNoteMaxLength);
            notification.Property(n => n.GroupKey).HasMaxLength(GroupKeyMaxLength)
                .HasComputedColumnSql(GroupKeySql, stored: true);
            notification.HasIndex(n => new { n.RecipientAccountId, n.SourceKey }).IsUnique()
                .HasDatabaseName(SourceIndex);
            notification.HasIndex(n => new { n.RecipientAccountId, n.CreatedAt, n.Id })
                .IsDescending(false, true, true)
                .HasDatabaseName(FeedIndex);
            notification.HasIndex(n => new { n.RecipientAccountId, n.GroupKey, n.CreatedAt })
                .HasDatabaseName(GroupIndex);
            notification.HasIndex(n => n.ActorAccountId);
        });
        modelBuilder.Entity<WebPushSubscription>(browser =>
        {
            browser.ToTable("push_subscriptions");
            browser.HasKey(s => s.Id);
            browser.Property(s => s.Id).ValueGeneratedNever();
            browser.Property(s => s.Endpoint).HasMaxLength(WebPushSubscription.EndpointMaxLength);
            browser.Property(s => s.P256dh).HasMaxLength(WebPushSubscription.KeyMaxLength);
            browser.Property(s => s.Auth).HasMaxLength(WebPushSubscription.KeyMaxLength);
            browser.HasIndex(s => s.Endpoint).IsUnique();
            browser.HasIndex(s => s.AccountId);
        });
        modelBuilder.Entity<NotificationChoice>(choice =>
        {
            choice.ToTable("channel_choices");
            // The settings endpoint writes the row with ON CONFLICT on this key (NotificationSettingsEndpoints).
            choice.HasKey(c => new { c.AccountId, c.Event, c.Channel });
            choice.Property(c => c.Event).HasConversion<string>().HasMaxLength(32);
            choice.Property(c => c.Channel).HasConversion<string>().HasMaxLength(16);
            // The digest walks the accounts that turned it on (ADR-0213).
            choice.HasIndex(c => new { c.Event, c.Channel, c.AccountId });
        });
        modelBuilder.Entity<WaitingMail>(waiting =>
        {
            waiting.ToTable("waiting_mails");
            waiting.HasKey(w => w.NotificationId);
            waiting.Property(w => w.NotificationId).ValueGeneratedNever();
            waiting.HasOne<Notification>().WithOne().HasForeignKey<WaitingMail>(w => w.NotificationId)
                .OnDelete(DeleteBehavior.Cascade);
            waiting.HasIndex(w => new { w.AccountId, w.CreatedAt });
        });
        modelBuilder.Entity<MailState>(state =>
        {
            state.ToTable("mail_states");
            state.HasKey(s => s.AccountId);
            state.Property(s => s.AccountId).ValueGeneratedNever();
        });
        modelBuilder.Entity<MutedThread>(thread =>
        {
            thread.ToTable("muted_threads");
            // The endpoint writes the row with ON CONFLICT on this key (MutedThreadEndpoints).
            thread.HasKey(m => new { m.AccountId, m.PostId });
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class NotificationsDesignTimeFactory : IDesignTimeDbContextFactory<NotificationsDbContext>
{
    public NotificationsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<NotificationsDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<NotificationsDbContext>(
            options, "Host=localhost;Database=design_time");
        return new NotificationsDbContext(options.Options);
    }
}
