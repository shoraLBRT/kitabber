using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Platform.Messaging;
using Platform.Persistence;

namespace Platform.Modules.Polls;

/// <summary>
/// The database of the Polls module: schema <c>polls</c> (ADR-0146). A poll refers to its post and author, a vote to
/// its account, only by their identifiers, with no foreign key to the schemas <c>posts</c> and <c>identity</c>
/// (FR-ID-1). The keys inside the schema cascade: a removed poll takes its options and votes with it.
/// </summary>
public sealed class PollsDbContext(DbContextOptions<PollsDbContext> options)
    : ModuleDbContext<PollsDbContext>(options), IModuleDbContext
{
    public static string Schema => "polls";

    public DbSet<Poll> Polls => Set<Poll>();

    public DbSet<PollOption> PollOptions => Set<PollOption>();

    public DbSet<Ballot> Ballots => Set<Ballot>();

    public DbSet<BallotChoice> BallotChoices => Set<BallotChoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        // The inbox of the consumer of account.deleted (ADR-0005): a repeated event is not handled twice.
        modelBuilder.AddOutboxTables();
        modelBuilder.Entity<Poll>(poll =>
        {
            poll.HasKey(p => p.Id);
            poll.Property(p => p.Question).HasMaxLength(300);
            // A save of the post reads all its polls at once.
            poll.HasIndex(p => p.PostId);
            poll.HasMany(p => p.Options).WithOne().HasForeignKey(o => o.PollId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PollOption>(option =>
        {
            option.HasKey(o => o.Id);
            option.Property(o => o.Text).HasMaxLength(100);
            option.HasIndex(o => new { o.PollId, o.Position });
        });
        modelBuilder.Entity<Ballot>(ballot =>
        {
            // One account, one vote (ADR-0146): the key refuses a second ballot of the same account in the same poll.
            ballot.HasKey(b => new { b.PollId, b.AccountId });
            ballot.HasOne<Poll>().WithMany().HasForeignKey(b => b.PollId).OnDelete(DeleteBehavior.Cascade);
            ballot.HasMany(b => b.Choices).WithOne()
                .HasForeignKey(c => new { c.PollId, c.AccountId }).OnDelete(DeleteBehavior.Cascade);
            // The erasure of a deleted account (ADR-0087).
            ballot.HasIndex(b => b.AccountId);
        });
        modelBuilder.Entity<BallotChoice>(choice =>
        {
            choice.HasKey(c => new { c.PollId, c.AccountId, c.OptionId });
            choice.HasOne<PollOption>().WithMany().HasForeignKey(c => c.OptionId).OnDelete(DeleteBehavior.Cascade);
            // The counts of a poll by option, and the voters of one option newest first (ADR-0006).
            choice.HasIndex(c => new { c.OptionId, c.VotedAt, c.AccountId });
        });
    }
}

/// <summary>For <c>dotnet ef migrations add</c>; no database is contacted.</summary>
public sealed class PollsDesignTimeFactory : IDesignTimeDbContextFactory<PollsDbContext>
{
    public PollsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PollsDbContext>();
        ModuleDatabaseServiceCollectionExtensions.UseModuleDatabase<PollsDbContext>(
            options, "Host=localhost;Database=design_time");
        return new PollsDbContext(options.Options);
    }
}
