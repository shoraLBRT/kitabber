using System.Text.Json.Serialization;

namespace Platform.Telegram.Gateway.BotApi;

// The fields of the Bot API the bridge reads (https://core.telegram.org/bots/api), under the names of its documentation.
internal sealed record ApiMessage
{
    [JsonRequired]
    public int MessageId { get; init; }

    [JsonRequired]
    public long Date { get; init; }

    public required ApiChat Chat { get; init; }

    public ApiUser? From { get; init; }

    public ApiChat? SenderChat { get; init; }

    public long? EditDate { get; init; }

    public string? MediaGroupId { get; init; }

    public int? MessageThreadId { get; init; }

    public ApiMessageNumber? ReplyToMessage { get; init; }

    public ApiOrigin? ForwardOrigin { get; init; }

    public bool IsAutomaticForward { get; init; }

    public string? Text { get; init; }

    public IReadOnlyList<ApiEntity>? Entities { get; init; }

    public string? Caption { get; init; }

    public IReadOnlyList<ApiEntity>? CaptionEntities { get; init; }

    public bool HasMediaSpoiler { get; init; }

    public IReadOnlyList<ApiFile>? Photo { get; init; }

    public ApiFile? Video { get; init; }

    public ApiFile? Animation { get; init; }

    public ApiFile? Audio { get; init; }

    public ApiFile? Voice { get; init; }

    public ApiFile? VideoNote { get; init; }

    public ApiFile? Sticker { get; init; }

    public ApiPoll? Poll { get; init; }

    public ApiFile? Document { get; init; }
}

internal sealed record ApiMessageNumber(int MessageId);

internal sealed record ApiChat(long Id, string Type, string? Title, string? Username);

internal sealed record ApiUser(long Id, bool IsBot, string FirstName, string? LastName, string? Username);

/// <summary>MessageOrigin: a channel is in <c>chat</c>, a group in <c>sender_chat</c>, a person in neither.</summary>
internal sealed record ApiOrigin(ApiChat? Chat, ApiChat? SenderChat, int? MessageId);

internal sealed record ApiEntity(string Type, int Offset, int Length, string? Url, string? Language);

/// <summary>Any file: PhotoSize, Video, Document and the others differ in which of these they have.</summary>
internal sealed record ApiFile
{
    public required string FileId { get; init; }

    public required string FileUniqueId { get; init; }

    public long? FileSize { get; init; }

    public string? FileName { get; init; }

    public string? MimeType { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    /// <summary>The side of a round video.</summary>
    public int? Length { get; init; }

    public int? Duration { get; init; }
}

internal sealed record ApiMemberUpdate(ApiChat Chat, ApiUser From, long Date, ApiMember NewChatMember);

/// <param name="Status"><c>creator</c>, <c>administrator</c>, <c>member</c>, <c>restricted</c>, <c>left</c> or <c>kicked</c>.</param>
/// <param name="IsMember">Given for <c>restricted</c> only: whether it is in the chat now.</param>
internal sealed record ApiMember(string Status, bool IsMember = true);

internal sealed record ApiPoll(string Question, IReadOnlyList<ApiPollOption> Options, bool IsAnonymous, bool AllowsMultipleAnswers);

internal sealed record ApiPollOption(string Text);
