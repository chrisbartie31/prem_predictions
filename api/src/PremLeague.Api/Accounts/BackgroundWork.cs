namespace PremLeague.Api.Accounts;

/// <summary>
/// Runs work after the response has gone, in its own scope, so a request that has something to do (send an
/// email) takes as long as one that doesn't. Failures are logged, never thrown at the caller.
/// </summary>
public class BackgroundWork(IServiceScopeFactory scopes, ILogger<BackgroundWork> logger)
{
    private readonly object _gate = new();
    private readonly List<Task> _running = [];

    public void Run<TService>(Func<TService, Task> work) where TService : notnull
    {
        var task = Task.Run(async () =>
        {
            try
            {
                using var scope = scopes.CreateScope();
                await work(scope.ServiceProvider.GetRequiredService<TService>());
            }
            catch (Exception ex)
            {
                logger.LogError("Background work failed: {Error}", ex.Message);
            }
        });

        lock (_gate)
        {
            _running.RemoveAll(t => t.IsCompleted);
            _running.Add(task);
        }
    }

    /// <summary>Waits for everything started so far. Used by tests.</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate)
            return Task.WhenAll(_running.ToArray());
    }
}
