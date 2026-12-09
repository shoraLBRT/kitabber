using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Messaging;
using Platform.Modules.Media.Gifs;
using Platform.Modules.Media.LinkCards;
using Platform.Modules.Media.LinkPreviews;
using Platform.Modules.Media.Loops;
using Platform.Modules.Media.Videos;
using Platform.Persistence;

using Platform.Modules.Media.Telegram;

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

    /// <summary>An account keeps a GIF among its favourites once (ADR-0162).</summary>
    public const string GifFavouriteIndex = "ux_media_gif_favourites_owner_gif";

    /// <summary>One copy of a Telegram file per owner (ADR-0240).</summary>
    public const string TelegramCopyIndex = "ux_media_telegram_copies_owner_file";

    public static string Schema => "media";

    public DbSet<MediaFile> Files => Set<MediaFile>();

    /// <summary>The processing of uploaded videos (E06-06, ADR-0135).</summary>
    public DbSet<MediaVideo> Videos => Set<MediaVideo>();

    /// <summary>The looping videos of animated GIFs (E06-08, ADR-0164).</summary>
    public DbSet<MediaLoop> Loops => Set<MediaLoop>();

    /// <summary>The link cards made for each account (E05-13, ADR-0144).</summary>
    public DbSet<StoredLinkCard> LinkCards => Set<StoredLinkCard>();

    /// <summary>The favourite GIFs of each account (E06-11, ADR-0162).</summary>
    public DbSet<GifFavourite> GifFavourites => Set<GifFavourite>();

    /// <summary>The copies of Telegram files into the library (E19-06, ADR-0240).</summary>
    public DbSet<TelegramFileCopy> TelegramCopies => Set<TelegramFileCopy>();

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
            file.Property(f => f.Scan).HasConversion<string>().HasMaxLength(16);
            file.Property(f => f.Threat).HasMaxLength(MediaFile.ThreatMaxLength);
            file.Property(f => f.ImageCheck).HasConversion<string>().HasMaxLength(16);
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
        modelBuilder.Entity<MediaLoop>(loop =>
        {
            loop.ToTable("media_loops");
            loop.HasKey(l => l.FileId);
            loop.Property(l => l.FileId).ValueGeneratedNever();
            loop.HasOne<MediaFile>().WithOne().HasForeignKey<MediaLoop>(l => l.FileId).OnDelete(DeleteBehavior.Cascade);
            loop.Property(l => l.Status).HasConversion<string>().HasMaxLength(16);
            loop.Property(l => l.Failure).HasMaxLength(32);
            loop.Property(l => l.OutputKey).HasMaxLength(255);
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

        modelBuilder.Entity<GifFavourite>(favourite =>
        {
            favourite.ToTable("media_gif_favourites");
            favourite.HasKey(f => f.Id);
            favourite.Property(f => f.Id).ValueGeneratedNever();
            favourite.Property(f => f.GifId).HasMaxLength(GifItem.MaxIdLength);
            favourite.Property(f => f.Title).HasMaxLength(GifItem.MaxTitleLength);
            favourite.Property(f => f.PreviewUrl).HasMaxLength(LinkUrls.MaxLength);
            favourite.Property(f => f.OriginalUrl).HasMaxLength(LinkUrls.MaxLength);
            favourite.HasIndex(f => new { f.OwnerAccountId, f.GifId }).IsUnique().HasDatabaseName(GifFavouriteIndex);
        });

        modelBuilder.Entity<TelegramFileCopy>(copy =>
        {
            copy.ToTable("media_telegram_copies");
            copy.HasKey(c => c.Id);
            copy.Property(c => c.Id).ValueGeneratedNever();
            copy.Property(c => c.FileUniqueId).HasMaxLength(TelegramFileCopy.FileUniqueIdMaxLength);
            copy.Property(c => c.FileId).HasMaxLength(TelegramFileCopy.FileIdMaxLength);
            copy.Property(c => c.Kind).HasMaxLength(TelegramFileCopy.KindMaxLength);
            copy.Property(c => c.FileName).HasMaxLength(MediaFile.FileNameMaxLength);
            copy.Property(c => c.InboxKey).HasMaxLength(255);
            copy.Property(c => c.Status).HasConversion<string>().HasMaxLength(16);
            copy.Property(c => c.Failure).HasConversion<string>().HasMaxLength(16);
            copy.Ignore(c => c.Finished);
            copy.HasIndex(c => new { c.OwnerAccountId, c.FileUniqueId }).IsUnique().HasDatabaseName(TelegramCopyIndex);
            copy.HasIndex(c => c.RequestId).IsUnique();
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
