using PremLeague.Api.Data;

namespace PremLeague.Api.Push;

/// <summary>Watches the competitions and sends notifications. Polls quickly only while a match is live.</summary>
public class PushSenderService(IServiceScopeFactory scopes, IEnumerable<IPushCompetition> competitions,
    TimeProvider clock, PushWake wake, ILogger<PushSenderService> logger) : BackgroundService
{
    public static readonly TimeSpan LiveEvery = TimeSpan.FromMinutes(1);
    /// <summary>
    /// With nothing on, the database is left to sleep (its free hours are limited). A new subscription
    /// ends the wait early; this is how long a moved kickoff can go unnoticed.
    /// </summary>
    public static readonly TimeSpan IdleAtMost = TimeSpan.FromHours(3);
    public static readonly TimeSpan LineupsEvery = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let start-up and the first fixture import finish first
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = IdleAtMost;
            foreach (var competition in await WatchedAsync(stoppingToken))
            {
                try
                {
                    wait = Min(wait, await PassAsync(competition, stoppingToken));
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // Keep running: the next pass tries again
                    logger.LogError(ex, "Notification pass for {Competition} failed", competition.Code);
                    wait = Min(wait, LiveEvery);
                }
            }
            await wake.WaitAsync(wait, stoppingToken);
        }
    }

    /// <summary>The Premier League always, and whichever other leagues subscriptions ask about right now.</summary>
    private async Task<IReadOnlyList<IPushCompetition>> WatchedAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var codes = await PushCompetitions.WantedAsync(scope.ServiceProvider.GetRequiredService<LeagueDbContext>(), ct);
            return [.. competitions, .. codes.Select(c => new LeaguePush(c))];
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Could not read which leagues to watch");
            return competitions.ToList();
        }
    }

    private async Task<TimeSpan> PassAsync(IPushCompetition competition, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var notifier = scope.ServiceProvider.GetRequiredService<PushNotifier>();
        var result = await notifier.RunAsync(competition.Code, await competition.GetMatchesAsync(scope.ServiceProvider, ct), ct);

        if (result.Active)
        {
            // A match is on: get fresh scores, then look again
            try { await competition.RefreshAsync(scope.ServiceProvider, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogWarning(ex, "Live refresh of {Competition} failed", competition.Code); }
            result = await notifier.RunAsync(competition.Code, await competition.GetMatchesAsync(scope.ServiceProvider, ct), ct);
        }
        return NextWait(result, clock.GetUtcNow().UtcDateTime);
    }

    public static TimeSpan NextWait(PassResult result, DateTime nowUtc)
    {
        if (result.Active) return LiveEvery;
        if (result.AwaitingLineups) return LineupsEvery;
        // Wake a minute before the next kick-off, or when the next line-ups fall due, but no later than
        // IdleAtMost from now
        var wait = result.NextKickoffUtc is { } next ? next - nowUtc - TimeSpan.FromMinutes(1) : IdleAtMost;
        if (result.NextLineupsUtc is { } lineups) wait = Min(wait, lineups - nowUtc);
        return wait < LiveEvery ? LiveEvery : Min(wait, IdleAtMost);
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
