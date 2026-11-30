using Microsoft.AspNetCore.Builder;

namespace Platform.Http;

/// <summary>What a write endpoint does, for the bans of accounts (E15-05, ADR-0171).</summary>
public enum AccountWrite
{
    /// <summary>Writes content or acts toward others: a post, a comment, a reaction, a subscription. A general ban stops it.</summary>
    Content,

    /// <summary>Writes a private message. A general ban and a messaging ban stop it.</summary>
    Messages,
}

/// <summary>The mark of an endpoint a banned account may not call (E15-05, ADR-0171).</summary>
/// <param name="Write">What the endpoint writes.</param>
public sealed record AccountWriteMetadata(AccountWrite Write);

/// <summary>The mark of a write endpoint a banned account may still call (E15-05, ADR-0171).</summary>
/// <param name="Reason">Why a ban leaves the endpoint open.</param>
public sealed record AllowedWhileRestrictedMetadata(string Reason);

/// <summary>
/// Marks the endpoints a banned account may not call (E15-05, ADR-0171). The Moderation module's middleware in the API
/// host reads the mark and answers <c>403</c> with the code <see cref="RestrictedCode"/>, the kind, the term and the
/// reason. The account's own settings, signing out and removing one's own content are marked
/// <see cref="AllowedWhileRestricted"/> instead: a banned account still reads and cleans up after itself.
/// </summary>
public static class AccountWrites
{
    /// <summary>The problem code of a write refused by a ban.</summary>
    public const string RestrictedCode = "account.restricted";

    /// <summary>A banned account may not call this endpoint.</summary>
    public static TBuilder RequiresUnrestrictedAccount<TBuilder>(this TBuilder builder, AccountWrite write = AccountWrite.Content)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new AccountWriteMetadata(write));

    /// <summary>
    /// A banned account may still call this write endpoint, for the given reason. Every authenticated write endpoint
    /// carries this mark or <see cref="RequiresUnrestrictedAccount"/>; a test of the API fails on one with neither.
    /// </summary>
    public static TBuilder AllowedWhileRestricted<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return builder.WithMetadata(new AllowedWhileRestrictedMetadata(reason));
    }
}
