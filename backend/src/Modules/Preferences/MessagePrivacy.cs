using Microsoft.EntityFrameworkCore;
using Platform.Modules.Preferences.Contracts;

namespace Platform.Modules.Preferences;

/// <summary>
/// «Кто может писать мне» of the section «Сообщения» for the Messages module (E13-08, ADR-0204): one read of the
/// account's row by its key; an account without a row has the default, everyone.
/// </summary>
internal sealed class MessagePrivacy(PreferencesDbContext db) : IMessagePrivacy
{
    public async Task<IncomingMessages> IncomingMessagesAsync(Guid accountId, CancellationToken cancellationToken) =>
        await db.AccountPreferences.AsNoTracking()
            .Where(p => p.AccountId == accountId)
            .Select(p => (IncomingMessages?)p.IncomingMessages)
            .FirstOrDefaultAsync(cancellationToken) ?? IncomingMessages.Everyone;
}
