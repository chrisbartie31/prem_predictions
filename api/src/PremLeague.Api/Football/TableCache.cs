namespace PremLeague.Api.Football;

public record Standing(int Position, string Team, string ShortName, int Played, int Won, int Drawn, int Lost,
    int GoalDifference, int Points);

public interface IStandingsSource
{
    Task<IReadOnlyList<Standing>> GetTableAsync(CancellationToken ct);
}

public record Table(DateTime UpdatedUtc, IReadOnlyList<Standing> Rows);

/// <summary>
/// Keeps the league table in memory, so however often players refresh, the football API
/// is asked at most once every few minutes.
/// </summary>
public class TableCache(TimeProvider clock, ILogger<TableCache> logger)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Table? _table;
    private DateTimeOffset _nextFetch;

    /// <summary>The latest table, or null if it has never been read successfully.</summary>
    public async Task<Table?> GetAsync(IStandingsSource source, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            if (now < _nextFetch)
                return _table;

            try
            {
                _table = new Table(now.UtcDateTime, await source.GetTableAsync(ct));
                _nextFetch = now + KeepFor;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // An out-of-date table is better than none
                logger.LogError(ex, "Could not read the league table");
                _nextFetch = now + RetryAfter;
            }

            return _table;
        }
        finally
        {
            _gate.Release();
        }
    }
}
