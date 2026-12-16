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

    /// <summary>The latest copy, or null if it has never been read successfully.</summary>
    public async Task<Snapshot<T>?> GetAsync(Func<CancellationToken, Task<IReadOnlyList<T>>> fetch, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            if (now < _nextFetch)
                return _latest;

            try
            {
                _latest = new Snapshot<T>(now.UtcDateTime, await fetch(ct));
                _nextFetch = now + keepFor;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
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
