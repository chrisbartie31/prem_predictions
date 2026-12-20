namespace PremLeague.Api.Football;

public record Snapshot<T>(DateTime UpdatedUtc, IReadOnlyList<T> Rows);

/// <summary>
/// Keeps a list from an outside service in memory, so however often players refresh,
/// the service is asked at most once per <paramref name="keepFor"/>.
/// </summary>
public class SnapshotCache<T>(TimeProvider clock, ILogger<SnapshotCache<T>> logger, TimeSpan keepFor)
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Snapshot<T>? _latest;
    private DateTimeOffset _nextFetch;

    /// <summary>
    /// The latest copy, or null if it has never been read successfully. <paramref name="maxAge"/> fetches
    /// sooner than usual for a caller that needs it fresher.
    /// </summary>
    public async Task<Snapshot<T>?> GetAsync(Func<CancellationToken, Task<IReadOnlyList<T>>> fetch, CancellationToken ct,
        TimeSpan? maxAge = null)
    {
        // While someone else is fetching, the copy already held will do, unless it is too old for this caller
        if (!await _gate.WaitAsync(0, ct))
        {
            if (_latest is { } held && maxAge is null)
                return held;
            await _gate.WaitAsync(ct);
        }

        try
        {
            var now = clock.GetUtcNow();
            var tooOld = maxAge is { } limit && _latest is not null && now - _latest.UpdatedUtc >= limit;
            if (now < _nextFetch && !tooOld)
                return _latest;

            try
            {
                // Not the caller's token: one impatient caller mustn't throw away a fetch the rest are waiting for.
                // The HTTP clients have their own time limits.
                _latest = new Snapshot<T>(now.UtcDateTime, await fetch(CancellationToken.None));
                _nextFetch = now + keepFor;
            }
            catch (Exception ex)
            {
                // An out-of-date copy is better than none
                logger.LogError(ex, "Could not refresh {Type}", typeof(T).Name);
                _nextFetch = now + RetryAfter;
            }

            return _latest;
        }
        finally
        {
            _gate.Release();
        }
    }
}
