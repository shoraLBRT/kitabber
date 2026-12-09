namespace Platform.Modules.Posts.Contracts;

/// <summary>
/// A new post of a linked Telegram channel waits for its author (E19-09, FR-TG-4, ADR-0242): the channel's relay is «по
/// подтверждению», or the post could not be published by itself. The post is the author's draft, made of the
/// channel's message; the offer to publish, edit or skip it — the notification — is #227. Published through the outbox
/// of the Posts module in the same transaction as the draft.
/// </summary>
/// <param name="PostId">The draft made of the channel's post.</param>
/// <param name="BlogId">The blog the channel is linked to.</param>
/// <param name="AuthorAccountId">The owner of the blog.</param>
/// <param name="Channel">The channel: the chat id in Telegram as a string.</param>
/// <param name="SourceUrl">The link to the original post.</param>
/// <param name="OccurredAt">When the proposal was made.</param>
public sealed record TelegramPostProposed(
    Guid PostId, Guid BlogId, Guid AuthorAccountId, string Channel, Uri SourceUrl, DateTimeOffset OccurredAt);
