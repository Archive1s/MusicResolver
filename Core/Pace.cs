namespace MusicResolver.Core;

/// <summary>YouTube has asked this connection to slow down.</summary>
public sealed class ThrottledException() : Exception("YouTube is limiting requests from your connection. Wait a while, then retry.");

/// <summary>
/// Spaces out everything sent to YouTube, and holds it all back for a while when YouTube asks for a break.
/// </summary>
public sealed class Pace(TimeSpan gap)
{
    private static readonly TimeSpan Break = TimeSpan.FromSeconds(30);
    /// <summary>Breaks in a row, with nothing getting through, before giving up.</summary>
    private const int MaxBreaks = 20;
    private readonly Lock _lock = new();
    private DateTime _next = DateTime.MinValue;
    private DateTime _resumeAt = DateTime.MinValue;
    private int _strikes;

    /// <summary>Time left in the current break, or zero.</summary>
    public TimeSpan Remaining
    {
        get { lock (_lock) return _resumeAt > DateTime.UtcNow ? _resumeAt - DateTime.UtcNow : TimeSpan.Zero; }
    }

    public async Task WaitTurnAsync(CancellationToken token)
    {
        while (true)
        {
            TimeSpan delay;
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                if (_resumeAt > now) delay = _resumeAt - now;
                else
                {
                    var slot = _next > now ? _next : now;
                    _next = slot + gap;
                    delay = slot - now;
                    if (delay <= TimeSpan.Zero) return;
                    _next = slot; // Not taken yet: come back for it when it is due.
                }
            }
            await Task.Delay(delay < TimeSpan.FromMilliseconds(15) ? TimeSpan.FromMilliseconds(15) : delay, token).ConfigureAwait(false);
        }
    }

    /// <summary>Starts a break. Returns false once YouTube has refused so often that retrying is pointless for now.</summary>
    public bool TakeBreak()
    {
        lock (_lock)
        {
            // Requests already in flight fail together; count them as one refusal.
            if (_resumeAt > DateTime.UtcNow) return true;
            if (_strikes >= MaxBreaks) return false;
            _strikes++;
            _resumeAt = DateTime.UtcNow + Break;
            return true;
        }
    }

    public void Succeeded() { lock (_lock) if (_resumeAt <= DateTime.UtcNow) _strikes = 0; }

    /// <summary>The user asked to try again, so allow a fresh round of breaks.</summary>
    public void Reset() { lock (_lock) _strikes = 0; }
}
