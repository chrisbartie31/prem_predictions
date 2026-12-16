using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PremLeague.Api.Football;

namespace PremLeague.Tests;

public sealed class BadgeTests
{
    private sealed class StubHandler(string json) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }

    [Fact]
    public async Task Each_competition_is_asked_for_once_and_clubs_without_a_crest_are_left_out()
    {
        var handler = new StubHandler("""
        {"teams":[
          {"name":"Manchester City FC","shortName":"Man City","crest":"https://example.test/65.png"},
          {"name":"Nowhere FC","shortName":"Nowhere","crest":null}
        ]}
        """);
        var source = new FootballDataBadgeClient(new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") });
        var cache = new BadgeCache(TimeProvider.System, NullLogger<SnapshotCache<ClubBadge>>.Instance);

        await cache.GetAsync("PL", source, default);
        var badges = await cache.GetAsync("PL", source, default);
        await cache.GetAsync("PD", source, default);

        Assert.Equal(new ClubBadge("Manchester City FC", "Man City", "https://example.test/65.png"),
            Assert.Single(badges!.Rows));
        Assert.Equal(["/competitions/PL/teams", "/competitions/PD/teams"], handler.Asked);
    }
}
