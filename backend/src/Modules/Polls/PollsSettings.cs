using Platform.Configuration;
using Platform.Http.RateLimiting;

namespace Platform.Modules.Polls;

/// <summary>The settings of the Polls module in the API host (docs/CONFIG.md).</summary>
public static class PollsSettings
{
    /// <summary>The votes and their removals of one account (ADR-0146): a person changes their mind, a script does not.</summary>
    public const string VotePolicy = "polls.votes";

    public static RateLimitPolicy VotePolicyDefaults { get; } = new(20, TimeSpan.FromMinutes(1));

    public static IReadOnlyList<Setting> All { get; } =
    [
        .. RateLimitingSettings.Policy(VotePolicy, VotePolicyDefaults, "votes in polls and their removals"),
    ];
}
