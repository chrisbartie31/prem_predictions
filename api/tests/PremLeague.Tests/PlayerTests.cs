using System.Net;
using System.Text;
using PremLeague.Api.Football;

namespace PremLeague.Tests;

public sealed class PlayerTests
{
    private sealed class StubHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }

    [Fact]
    public async Task Client_names_the_team_and_position_and_drops_players_who_have_left()
    {
        const string json = """
        {"teams":[{"id":15,"name":"Man City"}],
         "element_types":[{"id":4,"singular_name_short":"FWD"}],
         "elements":[
          {"id":1,"web_name":"Haaland","first_name":"Erling","second_name":"Haaland","team":15,"element_type":4,
           "status":"a","news":"","minutes":1339,"starts":15,"goals_scored":13,"assists":0,
           "expected_goals":"11.51","expected_assists":"1.03","clean_sheets":4,"goals_conceded":20,
           "saves":0,"yellow_cards":1,"red_cards":0,"total_points":101},
          {"id":2,"web_name":"Gone","first_name":"Has","second_name":"Gone","team":15,"element_type":4,
           "status":"u","news":"Left","minutes":0,"starts":0,"goals_scored":0,"assists":0,
           "expected_goals":"0.00","expected_assists":"0.00","clean_sheets":0,"goals_conceded":0,
           "saves":0,"yellow_cards":0,"red_cards":0,"total_points":0}
        ]}
        """;
        var http = new HttpClient(new StubHandler(json)) { BaseAddress = new Uri("https://example.test/") };

        var player = Assert.Single(await new FantasyPremierLeagueClient(http).GetPlayersAsync(default));

        Assert.Equal(new Player(1, "Haaland", "Erling Haaland", "Man City", "FWD", null,
            1339, 15, 13, 0, 11.51, 1.03, 4, 20, 0, 1, 0, 101), player);
    }
}
