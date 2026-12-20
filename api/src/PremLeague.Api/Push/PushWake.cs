namespace PremLeague.Api.Push;

/// <summary>Lets a new subscription end the sender's wait early.</summary>
public class PushWake
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Signal()
    {
        try { _signal.Release(); }
        catch (SemaphoreFullException) { } // already signalled
    }

    /// <summary>Returns after <paramref name="atMost"/>, or sooner if signalled.</summary>
    public Task WaitAsync(TimeSpan atMost, CancellationToken ct) => _signal.WaitAsync(atMost, ct);
}
