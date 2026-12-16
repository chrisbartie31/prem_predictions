using PremLeague.Api.History;

namespace PremLeague.Tests;

public sealed class HistoryTests
{
    private static HistoricMatch Result(int season, string home, int homeGoals, int awayGoals, string away) =>
        new(season, new DateOnly(season, 9, 1), home, away, homeGoals, awayGoals);

    [Fact]
    public void Text_files_are_read_with_or_without_times_and_half_time_scores()
    {
        const string text = """
            = English Premier League 1992/93

            # Date       Sat Aug 15 1992 - Tue May 11 1993

            ▪ Matchday 1
            Sat Aug 15
              Arsenal FC               2-4  Norwich City FC
              15:00  Coventry City     1-3 (1-1)  Sheffield Wed
                     Leeds             2-0 (2-0)  Wimbledon FC
            Sat Jan 2
              Chelsea FC               1-1  Oldham Athletic AFC
            """;

        var matches = OpenFootballClient.ParseText(1992, text);

        Assert.Equal(new HistoricMatch(1992, new DateOnly(1992, 8, 15), "Arsenal", "Norwich City", 2, 4), matches[0]);
        Assert.Equal(("Coventry City", "Sheffield Wednesday"), (matches[1].Home, matches[1].Away));
        Assert.Equal("Leeds United", matches[2].Home);
        Assert.Equal(new DateOnly(1993, 1, 2), matches[3].Date);
        Assert.Equal(4, matches.Count);
    }

    [Theory]
    [InlineData("AFC Bournemouth", "Bournemouth")]
    [InlineData("Sunderland AFC", "Sunderland")]
    [InlineData("Manchester United FC", "Manchester United")]
    [InlineData("Tottenham", "Tottenham Hotspur")]
    public void A_club_has_one_name(string given, string expected) =>
        Assert.Equal(expected, TeamNames.Normalise(given));

    [Fact]
    public void A_table_counts_points_and_takes_off_deductions()
    {
        var table = HistoryStats.Table(
        [
            Result(2023, "Everton", 3, 0, "Luton Town"),
            Result(2023, "Luton Town", 1, 1, "Everton"),
            Result(2022, "Luton Town", 9, 0, "Everton"), // another season
        ], 2023);

        Assert.Equal(new[] { "Luton Town", "Everton" }, table.Rows.Select(r => r.Team));
        Assert.Equal(new[] { 1, -4 }, table.Rows.Select(r => r.Points));
        Assert.Single(table.Notes);
    }

    [Fact]
    public void Head_to_head_counts_both_grounds_from_either_name()
    {
        var record = HistoryStats.Between(
        [
            Result(2001, "Arsenal", 2, 1, "Chelsea"),
            Result(2002, "Chelsea", 2, 0, "Arsenal"),
            Result(2003, "Chelsea", 0, 1, "Arsenal"),
            Result(2004, "Arsenal", 0, 0, "Chelsea"),
            Result(2004, "Arsenal", 5, 0, "Fulham"),
        ], "Arsenal FC", "Chelsea FC", recent: 2);

        Assert.Equal((4, 2, 1, 1), (record.Played, record.FirstWins, record.Draws, record.SecondWins));
        Assert.Equal(new[] { 2004, 2003 }, record.Recent.Select(m => m.Season));
    }
}
