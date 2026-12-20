using Microsoft.Extensions.Logging.Abstractions;
using PremLeague.Api.Football;
using PremLeague.Api.MatchDetail;

namespace PremLeague.Tests;

/// <summary>What happens when many ask at once, or an outside feed is slow.</summary>
public class UnderLoadTests
{
    private sealed class SlowFootballData : IFootballDataMatches
    {
        public readonly TaskCompletionSource Release = new();

        // Match 1 hangs until released; any other match answers at once that it doesn't exist
        public async Task<string?> GetMatchJsonAsync(int id, CancellationToken ct)
        {
            if (id == 1) await Release.Task;
            return null;
        }
    }

    private sealed class NoEspn : IEspnMatches
    {
        public Task<string?> GetScoreboardJsonAsync(string league, DateOnly day, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<string?> GetSummaryJsonAsync(string league, string eventId, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task A_slow_match_does_not_hold_up_another()
    {
        var feed = new SlowFootballData();
        var service = new MatchDetailService(feed, new NoEspn(), TimeProvider.System, NullLogger<MatchDetailService>.Instance);

        var stuck = service.GetAsync(1, default);
        var other = await service.GetAsync(2, default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(DetailOutcome.NotFound, other.Outcome);
        Assert.False(stuck.IsCompleted);
        feed.Release.SetResult();
        await stuck;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task While_one_caller_refreshes_the_others_get_the_copy_already_held()
    {
        var clock = new Clock();
        var cache = new SnapshotCache<int>(clock, NullLogger<SnapshotCache<int>>.Instance, TimeSpan.FromMinutes(5));
        await cache.GetAsync(_ => Task.FromResult<IReadOnlyList<int>>([1]), default);
        clock.Now += TimeSpan.FromMinutes(6);

        var release = new TaskCompletionSource<IReadOnlyList<int>>();
        var refreshing = cache.GetAsync(_ => release.Task, default);
        var waiting = await cache.GetAsync(_ => release.Task, default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, waiting!.Rows.Single());
        release.SetResult([2]);
        Assert.Equal(2, (await refreshing)!.Rows.Single());
    }
}
