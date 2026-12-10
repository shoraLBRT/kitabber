namespace Platform.Telegram.Gateway.Announcements;

/// <summary>
/// The messages the bot itself published in channels (ADR-0003, В12; ADR-0257): whether Telegram tells the bot of its
/// own post or not, the poller does not pass one on, so an announcement never comes back as a new post. While an
/// announcement of a channel is on its way, a new post of that channel waits for its number. Only the last
/// <see cref="Remembered"/> are kept, in memory: the core checks them again by the announcements it keeps.
/// </summary>
internal sealed class OwnMessages(TimeProvider time)
{
    /// <summary>How many of the last messages are remembered.</summary>
    public const int Remembered = 1000;

    /// <summary>The longest wait of a new post for an announcement on its way: longer than the Bot API is waited for.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(40);

    private readonly Lock _lock = new();
    private readonly Dictionary<long, int> _sending = [];
    private readonly HashSet<(long Chat, int Message)> _sent = [];
    private readonly Queue<(long Chat, int Message)> _order = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>An announcement to <paramref name="chat"/> starts; disposing the result ends it.</summary>
    public IDisposable Sending(long chat)
    {
        lock (_lock)
        {
            _sending[chat] = _sending.GetValueOrDefault(chat) + 1;
        }

        return new Send(this, chat);
    }

    /// <summary>The bot published <paramref name="message"/> in <paramref name="chat"/>.</summary>
    public void Sent(long chat, int message)
    {
        lock (_lock)
        {
            if (_sent.Add((chat, message)))
            {
                _order.Enqueue((chat, message));
                while (_order.Count > Remembered)
                {
                    _sent.Remove(_order.Dequeue());
                }
            }

            Signal();
        }
    }

    /// <summary>Whether the bot published <paramref name="message"/>; waits while an announcement of the chat is on its way.</summary>
    public async Task<bool> IsOwnAsync(long chat, int message, CancellationToken ct)
    {
        var until = time.GetTimestamp();
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (_sent.Contains((chat, message)))
                {
                    return true;
                }

                if (!_sending.ContainsKey(chat))
                {
                    return false;
                }

                changed = _changed.Task;
            }

            var left = LongestWait - time.GetElapsedTime(until);
            if (left <= TimeSpan.Zero)
            {
                return false;
            }

            try
            {
                await changed.WaitAsync(left, time, ct);
            }
            catch (TimeoutException)
            {
                // Checked once more above: the send may have ended at the last moment.
            }
        }
    }

    private void End(long chat)
    {
        lock (_lock)
        {
            if (_sending.TryGetValue(chat, out var count) && count > 1)
            {
                _sending[chat] = count - 1;
            }
            else
            {
                _sending.Remove(chat);
            }

            Signal();
        }
    }

    // Under the lock.
    private void Signal()
    {
        var changed = _changed;
        _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        changed.TrySetResult();
    }

    private sealed class Send(OwnMessages owner, long chat) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                owner.End(chat);
            }
        }
    }
}
