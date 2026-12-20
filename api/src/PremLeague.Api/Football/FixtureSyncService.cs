using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Football;

/// <summary>
/// Imports fixtures on start-up, then on a fixed interval while a match is near. In between it waits, so the
/// database can sleep: its free hours are limited.
/// </summary>
public class FixtureSyncService(
    IServiceScopeFactory scopes,
    IConfiguration config,
    TimeProvider clock,
    ILogger<FixtureSyncService> logger) : BackgroundService
{
    /// <summary>With no match near, how often postponements and new kickoff times are still looked for.</summary>
    public static readonly TimeSpan IdleEvery = TimeSpan.FromHours(3);
    private static readonly TimeSpan Before = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan After = TimeSpan.FromHours(4);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = Math.Max(1, config.GetValue("FootballData:SyncMinutes", 10));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));

        var nextImport = DateTime.MinValue;
        do
        {
            if (clock.GetUtcNow().UtcDateTime < nextImport)
                continue;

            try
            {
                using var scope = scopes.CreateScope();
                var importer = scope.ServiceProvider.GetRequiredService<FixtureImporter>();
                var count = await importer.ImportAsync(stoppingToken);
                logger.LogInformation("Imported {Count} fixtures", count);
                await SaveSnapshotAsync(scope.ServiceProvider, stoppingToken);
                nextImport = await NextImportAsync(scope.ServiceProvider.GetRequiredService<LeagueDbContext>(),
                    clock.GetUtcNow().UtcDateTime, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Keep running: the next tick tries again
                logger.LogError(ex, "Fixture import failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// The next tick while a match is near or still waiting for its result; otherwise shortly before the next
    /// kickoff, and no later than <see cref="IdleEvery"/> from now.
    /// </summary>
    public static async Task<DateTime> NextImportAsync(LeagueDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var from = nowUtc - After;
        var next = await db.Matches.AsNoTracking()
            .Where(m => m.KickoffUtc > from && m.Status != "FINISHED" && m.Status != "AWARDED"
                && m.Status != "POSTPONED" && m.Status != "CANCELLED")
            .OrderBy(m => m.KickoffUtc)
            .Select(m => (DateTime?)m.KickoffUtc)
            .FirstOrDefaultAsync(ct);
        var latest = nowUtc + IdleEvery;
        if (next is not { } kickoff) return latest;
        var due = kickoff - Before;
        return due <= nowUtc ? nowUtc : due < latest ? due : latest;
    }

    private async Task SaveSnapshotAsync(IServiceProvider services, CancellationToken ct)
    {
        if (services.GetService<FixtureSnapshots>() is not { } snapshots)
            return; // no object storage configured

        try
        {
            var count = await snapshots.SaveAsync(ct);
            logger.LogInformation("Saved {Count} fixtures to object storage", count);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Could not save the fixture snapshot");
        }
    }
}
