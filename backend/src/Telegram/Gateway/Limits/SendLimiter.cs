namespace Platform.Telegram.Gateway.Limits;

/// <summary>
/// The one turn of every message the gateway sends to Telegram (ADR-0003, Ф11; ADR-0258): no more than one message a
/// second in a chat and <see cref="PerSecond"/> in all chats. A chat Telegram asked to wait (429 and
/// <c>retry_after</c>) gets nothing until that time. A message never fails for the limits: it waits for its turn.
/// </summary>
internal sealed class SendLimiter(GatewayState state, TimeProvider time)
{
    /// <summary>How many messages a second the bot sends in all chats together.</summary>
    public const int PerSecond = 30;

    /// <summary>The pause between two messages in one chat.</summary>
    public static readonly TimeSpan PerChat = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan _window = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<long, DateTimeOffset> _chatReady = [];
    private readonly List<DateTimeOffset> _sends = [];

    /// <summary>Waits for the turn of a message to <paramref name="chatId"/> and takes it.</summary>
    public async Task WaitAsync(long chatId, CancellationToken ct)
    {
        using var waiting = state.SendWaiting();
        var turn = Take(chatId);
        var wait = turn - time.GetUtcNow();
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, time, ct);
        }
    }

    /// <summary>Telegram asked to wait <paramref name="retryAfter"/> before the next message to <paramref name="chatId"/>.</summary>
    public void Hold(long chatId, TimeSpan retryAfter)
    {
        state.SendRateLimited();
        var until = time.GetUtcNow() + retryAfter;
        lock (_lock)
        {
            if (!_chatReady.TryGetValue(chatId, out var ready) || ready < until)
            {
                _chatReady[chatId] = until;
            }
        }
    }

    private DateTimeOffset Take(long chatId)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            _sends.RemoveAll(sent => sent <= now - _window);
            foreach (var done in _chatReady.Where(c => c.Value <= now).Select(c => c.Key).ToList())
            {
                _chatReady.Remove(done);
            }

            var turn = _chatReady.TryGetValue(chatId, out var ready) && ready > now ? ready : now;
            // Any second around the turn holds fewer than PerSecond sends with it: so does every second that contains it.
            while (_sends.Where(sent => sent > turn - _window && sent < turn + _window).ToList() is { Count: >= PerSecond } near)
            {
                // After the earliest of them the window moves on.
                turn = near.Min() + _window;
            }

            _sends.Add(turn);
            _chatReady[chatId] = turn + PerChat;
            return turn;
        }
    }
}
