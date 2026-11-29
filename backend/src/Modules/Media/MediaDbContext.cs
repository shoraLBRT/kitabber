using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Messaging;
using Platform.Modules.Media.LinkCards;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Videos;
using Platform.Persistence;

namespace Platform.Modules.Media;

/// <summary>
/// The database of the Media module: schema <c>media</c>. A file refers to its owner only by the account_id, with no
/// foreign key to the schema <c>identity</c> (FR-ID-1).
/// </summary>
public sealed class MediaDbContext(DbContextOptions<MediaDbContext> options)
    : ModuleDbContext<MediaDbContext>(options), IModuleDbContext
{
    /// <summary>No two files share a storage key.</summary>
    public const string StorageKeyIndex = "ux_media_files_storage_key";

    /// <summary>An account has one card per link (ADR-0144).</summary>
    public const string LinkCardIndex = "ux_media_link_cards_owner_url";

    public static string Schema => "media";

    public DbSet<MediaFile> Files => Set<MediaFile>();

    /// <summary>The processing of uploaded videos (E06-06, ADR-0135).</summary>
    public DbSet<MediaVideo> Videos => Set<MediaVideo>();

    /// <summary>The link cards made for each account (E05-13, ADR-0144).</summary>
    public DbSet<StoredLinkCard> LinkCards => Set<StoredLinkCard>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<MediaFile>(file =>
        {
            file.ToTable("media_files");
            file.HasKey(f => f.Id);
            file.Property(f => f.Id).ValueGeneratedNever();
            file.Property(f => f.Kind).HasConversion<string>().HasMaxLength(16);
            file.Property(f => f.ContentType).HasMaxLength(127);
            file.Property(f => f.StorageKey).HasMaxLength(255);
            file.Property(f => f.FileName).HasMaxLength(MediaFile.FileNameMaxLength);
            file.Property(f => f.PreviewColor).HasMaxLength(7);
            file.HasIndex(f => f.StorageKey).IsUnique().HasDatabaseName(StorageKeyIndex);
            file.HasIndex(f => f.OwnerAccountId);
        });
        modelBuilder.Entity<MediaVideo>(video =>
        {
            video.ToTable("media_videos");
            video.HasKey(v => v.FileId);
            video.Property(v => v.FileId).ValueGeneratedNever();
            video.HasOne<MediaFile>().WithOne().HasForeignKey<MediaVideo>(v => v.FileId).OnDelete(DeleteBehavior.Cascade);
            video.Property(v => v.Status).HasConversion<string>().HasMaxLength(16);
            video.Property(v => v.Failure).HasMaxLength(32);
            video.Property(v => v.OutputKey).HasMaxLength(255);
        });

        modelBuilder.Entity<StoredLinkCard>(card =>
        {
            card.ToTable("media_link_cards");
            card.HasKey(c => c.Id);
            card.Property(c => c.Id).ValueGeneratedNever();
            card.Property(c => c.Url).HasMaxLength(LinkUrls.MaxLength);
            card.Property(c => c.Host).HasMaxLength(255);
            card.Property(c => c.Title).HasMaxLength(PreviewParsing.MaxTitle);
            card.Property(c => c.Description).HasMaxLength(PreviewParsing.MaxDescription);
            card.Property(c => c.SiteName).HasMaxLength(PreviewParsing.MaxName);
            card.HasIndex(c => new { c.OwnerAccountId, c.Url }).IsUnique().HasDatabaseName(LinkCardIndex);
        });

        // The outbox of the transcoding jobs (ADR-0135): a job leaves only with the upload it is for.
        modelBuilder.AddOutboxTables();
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class MediaDesignTimeFactory : IDesignTimeDbContextFactory<MediaDbContext>
{
    public MediaDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<MediaDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<MediaDbContext>(
            options, "Host=localhost;Database=design_time");
        return new MediaDbContext(options.Options);
    }
}
