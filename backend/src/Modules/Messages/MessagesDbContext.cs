using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Persistence;

namespace Platform.Modules.Messages;

/// <summary>The database of the Messages module: schema <c>messages</c> (ADR-0201).</summary>
public sealed class MessagesDbContext(DbContextOptions<MessagesDbContext> options)
    : ModuleDbContext<MessagesDbContext>(options), IModuleDbContext
{
    /// <summary>The primary key of the pictures: a picture is in one message only (ADR-0215).</summary>
    public const string ImageKey = "pk_message_images";

    public static string Schema => "messages";

    public DbSet<Dialog> Dialogs => Set<Dialog>();

    public DbSet<DirectMessage> Messages => Set<DirectMessage>();

    /// <summary>The pictures of the messages (E13-04, ADR-0215).</summary>
    public DbSet<MessageImage> Images => Set<MessageImage>();

    /// <summary>The keys of the deleted messages (E13-05, ADR-0216).</summary>
    public DbSet<DeletedMessageKey> DeletedKeys => Set<DeletedMessageKey>();

    /// <summary>Who got which text from whom lately (E13-09, ADR-0218).</summary>
    public DbSet<SentText> SentTexts => Set<SentText>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Dialog>(dialog =>
        {
            dialog.ToTable("dialogs");
            dialog.HasKey(d => d.Id);
            // One dialog per pair: the pair is kept in one order (Dialog.Pair), so (a, b) and (b, a) are the same row.
            dialog.HasIndex(d => new { d.FirstAccountId, d.SecondAccountId }).IsUnique();
            dialog.HasIndex(d => d.SecondAccountId);
            dialog.HasIndex(d => new { d.StartedByAccountId, d.CreatedAt });
        });
        modelBuilder.Entity<SentText>(text =>
        {
            text.ToTable("sent_texts");
            text.HasKey(t => new { t.SenderAccountId, t.Fingerprint, t.RecipientAccountId });
            text.Property(t => t.Fingerprint).HasMaxLength(64);
            text.HasIndex(t => t.At);
        });
        modelBuilder.Entity<DirectMessage>(message =>
        {
            message.ToTable("messages");
            message.HasKey(m => m.Id);
            message.Property(m => m.Text).HasMaxLength(DirectMessage.TextMaxLength);
            message.Ignore(m => m.EditableUntil);
            message.HasOne<Dialog>().WithMany().HasForeignKey(m => m.DialogId).OnDelete(DeleteBehavior.Cascade);
            message.HasIndex(m => new { m.DialogId, m.SentAt, m.Id });
            // A repeated send of the same message (the network dropped the answer) finds the first one (ADR-0203).
            message.HasIndex(m => new { m.SenderAccountId, m.ClientId }).IsUnique().HasFilter("client_id IS NOT NULL");
        });
        modelBuilder.Entity<DeletedMessageKey>(key =>
        {
            key.ToTable("deleted_message_keys");
            key.HasKey(k => new { k.SenderAccountId, k.ClientId });
        });
        modelBuilder.Entity<MessageImage>(image =>
        {
            image.ToTable("message_images");
            image.HasKey(i => i.MediaId).HasName(ImageKey);
            image.Property(i => i.MediaId).ValueGeneratedNever();
            image.HasOne<DirectMessage>().WithMany(m => m.Images).HasForeignKey(i => i.MessageId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class MessagesDesignTimeFactory : IDesignTimeDbContextFactory<MessagesDbContext>
{
    public MessagesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<MessagesDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<MessagesDbContext>(
            options, "Host=localhost;Database=design_time");
        return new MessagesDbContext(options.Options);
    }
}
