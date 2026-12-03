namespace Platform.Modules.Reactions.Contracts;

/// <summary>An action a karma threshold limits (FR-REACT, spec section 3, E10-06, ADR-0185).</summary>
public enum KarmaAction
{
    /// <summary>Putting a reaction on a post or a comment; taking one's own back is never limited.</summary>
    React = 1,

    /// <summary>Creating a topic (E11-11).</summary>
    CreateTopic = 2,
}

/// <summary>
/// The karma of an account (E10-06, ADR-0185): the sum of the ratings of the posts and comments it wrote, counted again
/// by a background pass of the Reactions module, and the thresholds the settings put on actions. An account the pass has
/// not counted, or whose content nobody rated, has a karma of zero. The caller never reads the schema <c>reactions</c>.
/// </summary>
public interface IAccountKarma
{
    /// <summary>The karma of <paramref name="accountId"/> as the last pass counted it.</summary>
    Task<int> KarmaOfAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the karma of <paramref name="accountId"/> reaches the threshold of <paramref name="action"/> in the
    /// settings as they are now.
    /// </summary>
    Task<bool> AllowsAsync(Guid accountId, KarmaAction action, CancellationToken cancellationToken);
}

/// <summary>The refusal of an action for low karma, the same in every module that asks (ADR-0185).</summary>
public static class KarmaProblems
{
    /// <summary>The problem code of a 403 for karma below the threshold of the action.</summary>
    public const string TooLowCode = "karma.too_low";

    /// <summary>What the person reads (spec section 1: «Слишком маленькая карма»).</summary>
    public const string TooLowDetail =
        "Слишком маленькая карма: это действие станет доступно, когда другие оценят ваши посты и комментарии.";
}
