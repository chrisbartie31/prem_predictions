using PremLeague.Api.MatchDetail;

namespace PremLeague.Api.Push;

/// <summary>Says whether a match's starting line-ups have been published.</summary>
public interface ILineupSource
{
    Task<bool> AreOutAsync(int matchId, CancellationToken ct);
}

/// <summary>Asks the same cached source as the app's match page.</summary>
public class MatchDetailLineups(MatchDetailService details) : ILineupSource
{
    public async Task<bool> AreOutAsync(int matchId, CancellationToken ct) =>
        // Both elevens: one side alone, or a bare squad list, isn't the news yet
        (await details.GetAsync(matchId, ct)).Detail?.Lineups is { Home.Starters.Count: >= 11, Away.Starters.Count: >= 11 };
}
