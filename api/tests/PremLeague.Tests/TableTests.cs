using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PremLeague.Api.Football;

namespace PremLeague.Tests;

public sealed class TableTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Source : IStandingsSource
    {
        public int Calls;
        public bool Fails;

        public Task<IReadOnlyList<TableRow>> GetTableAsync(CancellationToken ct)
        {
            Calls++;
            if (Fails) throw new HttpRequestException("rate limited");
            return Task.FromResult<IReadOnlyList<TableRow>>(
                [new TableRow(1, "Arsenal FC", "Arsenal", 16, 12, 3, 1, 20, 39)]);
        }
    }

    private readonly Clock _clock = new();
    private readonly Source _source = new();

    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(5);

    private SnapshotCache<TableRow> Cache() => new(_clock, NullLogger<SnapshotCache<TableRow>>.Instance, KeepFor);

    [Fact]
    public async Task Refreshing_often_asks_the_football_api_once()
    {
        var cache = Cache();

        await cache.GetAsync(_source.GetTableAsync, default);
        await cache.GetAsync(_source.GetTableAsync, default);
        Assert.Equal(1, _source.Calls);

        _clock.Now += KeepFor;
        await cache.GetAsync(_source.GetTableAsync, default);
        Assert.Equal(2, _source.Calls);
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_old_table_and_waits_before_retrying()
    {
        var cache = Cache();
        var first = await cache.GetAsync(_source.GetTableAsync, default);

        _clock.Now += KeepFor;
        _source.Fails = true;
        Assert.Same(first, await cache.GetAsync(_source.GetTableAsync, default));
        Assert.Same(first, await cache.GetAsync(_source.GetTableAsync, default));
        Assert.Equal(2, _source.Calls);
    }

    [Fact]
    public async Task There_is_no_table_until_one_has_been_read()
    {
        _source.Fails = true;

        Assert.Null(await Cache().GetAsync(_source.GetTableAsync, default));
    }

    private sealed class StubHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }

    [Fact]
    public async Task Client_reads_the_overall_table()
    {
        const string json = """
        {"standings":[{"type":"TOTAL","table":[
          {"position":1,"team":{"name":"Arsenal FC","shortName":"Arsenal"},"playedGames":16,
           "won":12,"draw":3,"lost":1,"points":39,"goalDifference":20}
        ]}]}
        """;
        var http = new HttpClient(new StubHandler(json)) { BaseAddress = new Uri("https://example.test/") };

        var row = Assert.Single(await new FootballDataClient(http).GetTableAsync(default));

        Assert.Equal(new TableRow(1, "Arsenal FC", "Arsenal", 16, 12, 3, 1, 20, 39), row);
    }
}
