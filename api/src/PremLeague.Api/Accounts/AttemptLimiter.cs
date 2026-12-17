using System.Collections.Concurrent;

namespace PremLeague.Api.Accounts;

/// <summary>
/// A small in-memory rate limit: at most N attempts per key in a sliding window. Fine for a single instance;
/// a restart forgets everything, which only ever lets a few extra attempts through.
/// </summary>
public class AttemptLimiter(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, Queue<DateTime>> _attempts = new();
    private DateTime _lastSweep;

    /// <summary>Counts an attempt and returns false when the key has used up its allowance.</summary>
    public bool TryAcquire(string key, int limit, TimeSpan window)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        Sweep(now, window);

        var queue = _attempts.GetOrAdd(key, _ => new Queue<DateTime>());
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() >= window)
                queue.Dequeue();
            if (queue.Count >= limit)
                return false;
            queue.Enqueue(now);
            return true;
        }
    }

    // Keeps the table from growing without bound
    private void Sweep(DateTime now, TimeSpan window)
    {
        if (now - _lastSweep < window)
            return;
        _lastSweep = now;
        foreach (var (key, queue) in _attempts)
            lock (queue)
                if (queue.Count == 0 || now - queue.Last() >= window)
                    _attempts.TryRemove(key, out _);
    }
}
