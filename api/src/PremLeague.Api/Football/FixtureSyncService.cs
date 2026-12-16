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
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Keep running: the next tick tries again
                logger.LogError(ex, "Fixture import failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
