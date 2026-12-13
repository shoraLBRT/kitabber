namespace Platform.Modules.Media.Contracts;

/// <summary>Why a generated audio file was not stored (E17-12, ADR-0272).</summary>
public enum GeneratedAudioRefusal
{
    /// <summary>The bytes are not an audio format the storage accepts (MP3, M4A, OGG, WAV, FLAC), judged by content.</summary>
    UnsupportedType = 1,

    /// <summary>The file is empty or larger than the limit of an audio upload (<c>Media:MaxBytes:Audio</c>).</summary>
    TooLarge = 2,
}

/// <summary>The outcome of <see cref="IGeneratedAudio.StoreAsync"/>: the stored file, or why there is none.</summary>
/// <param name="File">The stored audio file; <c>null</c> when it was refused.</param>
/// <param name="Refusal">Why it was refused; <c>null</c> on success.</param>
public sealed record GeneratedAudio(MediaFileSummary? File, GeneratedAudioRefusal? Refusal);

/// <summary>
/// Audio the platform itself made — the reading of a post aloud (E17-12, ADR-0272) — kept in the media storage like an
/// uploaded audio file and served by <c>GET /api/v1/media/{id}/audio</c>. The module that made it owns its lifetime: it
/// stores the file, names it (so the cleanup of unused files keeps it, ADR-0193) and removes it when it is no longer
/// wanted.
/// </summary>
public interface IGeneratedAudio
{
    /// <summary>
    /// Stores <paramref name="content"/> as an audio file of <paramref name="ownerAccountId"/> under the same type and
    /// size checks as an upload. Nothing a person sent is in it, so it is not queued for the antivirus.
    /// </summary>
    Task<GeneratedAudio> StoreAsync(Guid ownerAccountId, byte[] content, CancellationToken cancellationToken);

    /// <summary>Removes the audio file <paramref name="mediaId"/> from the storage and the library; a missing one is not an error.</summary>
    Task DeleteAsync(Guid mediaId, CancellationToken cancellationToken);
}
