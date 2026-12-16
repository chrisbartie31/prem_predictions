namespace PremLeague.Api.Football;

public record TableRow(int Position, string Team, string ShortName, int Played, int Won, int Drawn, int Lost,
    int GoalDifference, int Points);

public interface IStandingsSource
{
    Task<IReadOnlyList<TableRow>> GetTableAsync(CancellationToken ct);
}
