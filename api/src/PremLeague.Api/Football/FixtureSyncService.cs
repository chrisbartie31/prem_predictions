namespace PremLeague.Api.Football;

/// <summary>Imports fixtures on start-up and then on a fixed interval.</summary>
public class FixtureSyncService(
    IServiceScopeFactory scopes,
    IConfiguration config,
    ILogger<FixtureSyncService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = Math.Max(1, config.GetValue("FootballData:SyncMinutes", 10));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));

        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var importer = scope.ServiceProvider.GetRequiredService<FixtureImporter>();
                var count = await importer.ImportAsync(stoppingToken);
                logger.LogInformation("Imported {Count} fixtures", count);
                await SaveSnapshotAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Keep running: the next tick tries again
                logger.LogError(ex, "Fixture import failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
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
