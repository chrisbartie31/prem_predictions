using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Football;
using PremLeague.Api.Push;

namespace PremLeague.Tests;

public sealed class PushTests : IAsyncLifetime
{
    private const string Endpoint = "https://fcm.googleapis.com/fcm/send/abc123";
    // A real-looking P-256 point (65 bytes, 0x04 first) and 16-byte auth secret, both base64url
    private static readonly string P256dh = Base64Url([0x04, .. Enumerable.Range(1, 64).Select(i => (byte)i)]);
    private static readonly string Auth = Base64Url(Enumerable.Range(1, 16).Select(i => (byte)i).ToArray());

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private readonly FakeSender _sender = new();
    private static readonly DateTime Now = new(2026, 12, 20, 15, 0, 0, DateTimeKind.Utc);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class FakeSender : IPushSender
    {
        public List<(PushSubscription Sub, JsonElement Payload)> Sent { get; } = [];
        public HashSet<string> GoneEndpoints { get; } = [];

        public Task<PushOutcome> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken ct)
        {
            lock (Sent) Sent.Add((subscription, JsonDocument.Parse(payloadJson).RootElement.Clone()));
            return Task.FromResult(GoneEndpoints.Contains(subscription.Endpoint) ? PushOutcome.Gone : PushOutcome.Sent);
        }
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private readonly FixedClock _clock = new(Now);

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using (var db = NewDb()) await db.Database.EnsureCreatedAsync();
        await StartApp(new PushOptions("pub", "priv", "mailto:test@example.com", false, 30));
    }

    private async Task StartApp(PushOptions options)
    {
        if (_app is not null) await _app.DisposeAsync();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<LeagueDbContext>(o => o.UseSqlite(_connection));
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<PushRateLimiter>();
        builder.Services.AddCors(o => o.AddPolicy("test", p => p.AllowAnyOrigin()));
        _app = builder.Build();
        _app.UseCors();
        _app.MapPushEndpoints("test");
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        _connection.Dispose();
    }

    private LeagueDbContext NewDb() => new(new DbContextOptionsBuilder<LeagueDbContext>().UseSqlite(_connection).Options);

    private static object Body(string endpoint = Endpoint, string[]? teams = null, object? events = null) =>
        new { endpoint, keys = new { p256dh = P256dh, auth = Auth }, teams = teams ?? ["Arsenal FC"], events };

    // ---- subscriptions ----

    [Fact]
    public async Task Subscribing_stores_the_teams_and_every_event_is_on_by_default()
    {
        var response = await _http.PostAsJsonAsync("/api/push/subscribe", Body(teams: ["Arsenal FC", "arsenal fc", "Chelsea FC"]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await NewDb().PushSubscriptions.SingleAsync();
        Assert.Equal(["Arsenal FC", "Chelsea FC"], saved.TeamList);
        Assert.True(saved.Kickoff && saved.Goal && saved.FullTime);
    }

    [Fact]
    public async Task Subscribing_again_for_the_same_endpoint_updates_it()
    {
        await _http.PostAsJsonAsync("/api/push/subscribe", Body());
        var again = await _http.PostAsJsonAsync("/api/push/subscribe",
            Body(teams: ["Everton FC"], events: new { goal = false }));

        var json = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.GetProperty("created").GetBoolean());
        var saved = await NewDb().PushSubscriptions.SingleAsync();
        Assert.Equal(["Everton FC"], saved.TeamList);
        Assert.False(saved.Goal);
        Assert.True(saved.Kickoff);
    }

    [Fact]
    public async Task Unsubscribing_removes_it_and_is_harmless_twice()
    {
        await _http.PostAsJsonAsync("/api/push/subscribe", Body());

        var first = await (await _http.PostAsJsonAsync("/api/push/unsubscribe", new { endpoint = Endpoint }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var second = await _http.PostAsJsonAsync("/api/push/unsubscribe", new { endpoint = Endpoint });

        Assert.True(first.GetProperty("removed").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Empty(await NewDb().PushSubscriptions.ToListAsync());
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/x")]       // not https
    [InlineData("https://evil.example.com/hook")]               // not a push service
    [InlineData("https://127.0.0.1/x")]
    [InlineData("https://fcm.googleapis.com:8443/x")]
    [InlineData("not a url")]
    public async Task Bad_endpoints_are_refused(string endpoint)
    {
        var response = await _http.PostAsJsonAsync("/api/push/subscribe", Body(endpoint));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await NewDb().PushSubscriptions.ToListAsync());
    }

    [Fact]
    public async Task Bad_keys_and_oversized_lists_are_refused()
    {
        var badKey = await _http.PostAsJsonAsync("/api/push/subscribe",
            new { endpoint = Endpoint, keys = new { p256dh = "AAAA", auth = Auth } });
        var tooMany = await _http.PostAsJsonAsync("/api/push/subscribe",
            Body(teams: Enumerable.Range(0, 31).Select(i => $"Team {i}").ToArray()));
        var longName = await _http.PostAsJsonAsync("/api/push/subscribe", Body(teams: [new string('x', 61)]));
        var longEndpoint = await _http.PostAsJsonAsync("/api/push/subscribe",
            Body("https://fcm.googleapis.com/" + new string('a', 1000)));

        Assert.All([badKey, tooMany, longName, longEndpoint], r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
    }

    [Fact]
    public async Task One_address_can_only_subscribe_so_often_in_an_hour()
    {
        await StartApp(new PushOptions("pub", "priv", "mailto:test@example.com", false, 3));

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/api/push/subscribe", Body($"https://fcm.googleapis.com/x/{i}"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await _http.PostAsJsonAsync("/api/push/subscribe", Body("https://fcm.googleapis.com/x/9"))).StatusCode);

        _clock.Now = Now.AddHours(1).AddMinutes(1);
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/api/push/subscribe", Body("https://fcm.googleapis.com/x/9"))).StatusCode);
    }

    [Fact]
    public async Task Without_keys_everything_answers_503_push_not_configured()
    {
        await StartApp(new PushOptions(null, null, null, false, 30));

        foreach (var response in new[]
                 {
                     await _http.GetAsync("/api/push/key"),
                     await _http.PostAsJsonAsync("/api/push/subscribe", Body()),
                     await _http.PostAsJsonAsync("/api/push/unsubscribe", new { endpoint = Endpoint }),
                 })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("push-not-configured", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task The_public_key_is_served_when_configured()
    {
        var json = await _http.GetFromJsonAsync<JsonElement>("/api/push/key");

        Assert.Equal("pub", json.GetProperty("publicKey").GetString());
    }

    [Theory]
    [InlineData("mailto:me@example.com", true)]
    [InlineData("https://example.com", true)]
    [InlineData("http://example.com", false)]
    [InlineData("me@example.com", false)]
    [InlineData(null, false)]
    public void The_subject_must_be_a_mailto_or_https_address(string? subject, bool valid) =>
        Assert.Equal(valid, new PushOptions("a", "b", subject, false, 30).IsConfigured);

    // ---- single matches and other leagues ----

    [Fact]
    public async Task Subscribing_stores_leagues_and_chosen_matches()
    {
        var response = await _http.PostAsJsonAsync("/api/push/subscribe", new
        {
            endpoint = Endpoint, keys = new { p256dh = P256dh, auth = Auth }, teams = new[] { "Barça" },
            leagues = new[] { "PD", "PD" }, matches = new[] { new { competition = "SCO1", id = 7 } },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await NewDb().PushSubscriptions.SingleAsync();
        Assert.Equal(["PD"], saved.LeagueList);
        Assert.Equal(["SCO1:7"], saved.MatchList);
        Assert.Equal(["PD", "SCO1"], await PushCompetitions.WantedAsync(NewDb(), default));
    }

    [Theory]
    [InlineData("XX", 1)]
    [InlineData("PD", 0)]
    public async Task An_unknown_league_or_match_is_refused(string competition, int id)
    {
        var response = await _http.PostAsJsonAsync("/api/push/subscribe", new
        {
            endpoint = Endpoint, keys = new { p256dh = P256dh, auth = Auth }, matches = new[] { new { competition, id } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void A_match_is_wanted_if_chosen_or_a_followed_club_plays_in_their_league()
    {
        var subscription = new PushSubscription
        {
            Endpoint = Endpoint, P256dh = P256dh, Auth = Auth, Teams = "Rangers", Leagues = "SCO1", Matches = "PD:5",
        };
        PushMatch In(string competition, int id, string home) => new(competition, id, Now, "IN_PLAY", home, "Other", 0, 0);

        Assert.True(subscription.Cares(In("SCO1", 1, "Rangers")));
        Assert.False(subscription.Cares(In("CHI1", 1, "Rangers"))); // another club of the same name
        Assert.True(subscription.Cares(In("PD", 5, "Valencia")));
        Assert.False(subscription.Cares(In("PD", 6, "Valencia")));
        Assert.False(subscription.Cares(In("SA", 5, "Valencia")));
    }

    [Fact]
    public async Task A_league_first_seen_part_way_through_reports_from_there()
    {
        await using (var db = NewDb())
        {
            db.PushSubscriptions.Add(new PushSubscription
            {
                Id = Guid.NewGuid(), Endpoint = Endpoint, P256dh = P256dh, Auth = Auth, Matches = "PD:9",
            });
            await db.SaveChangesAsync();
        }
        async Task Pass(params PushMatch[] matches)
        {
            await using var db = NewDb();
            await Notifier(db).RunAsync("PD", matches, default);
        }
        PushMatch Live(int home) => new("PD", 9, Now.AddHours(-1), "IN_PLAY", "Valencia", "Sevilla", home, 0);

        await Pass();          // the league's first pass
        await Pass(Live(1));   // first sight of a match already an hour old
        Assert.Empty(_sender.Sent);

        await Pass(Live(2));
        Assert.Equal("PD-9-goal", Assert.Single(SentEvents()));
    }

    [Fact]
    public async Task A_cache_fetches_sooner_for_a_caller_that_needs_it_fresher()
    {
        var fetches = 0;
        var cache = new SnapshotCache<int>(_clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SnapshotCache<int>>.Instance, TimeSpan.FromMinutes(5));
        Task<IReadOnlyList<int>> Fetch(CancellationToken _) => Task.FromResult<IReadOnlyList<int>>([++fetches]);

        await cache.GetAsync(Fetch, default);
        _clock.Now = Now.AddMinutes(2);
        await cache.GetAsync(Fetch, default);
        Assert.Equal(1, fetches);
        await cache.GetAsync(Fetch, default, LeaguePush.LiveAge);
        Assert.Equal(2, fetches);
    }

    // ---- sender ----

    private static PushMatch Match(string status, int? home = null, int? away = null, int id = 1,
        string homeTeam = "Arsenal FC", string awayTeam = "Chelsea FC") =>
        new("PL", id, Now.AddMinutes(-5), status, homeTeam, awayTeam, home, away);

    private PushNotifier Notifier(LeagueDbContext db) => new(db, _sender, _lineups, _clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<PushNotifier>.Instance);

    private sealed class FakeLineups : ILineupSource
    {
        public bool Out;
        public int Asked;
        public Task<bool> AreOutAsync(int matchId, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(Out);
        }
    }

    private readonly FakeLineups _lineups = new();

    [Fact]
    public async Task Lineups_are_announced_once_when_named_and_only_asked_about_when_wanted()
    {
        var soon = Match("TIMED") with { KickoffUtc = Now.AddMinutes(60) };
        var later = Match("TIMED", id: 2) with { KickoffUtc = Now.AddHours(3) };
        await Run(soon); // the first pass records without sending

        await Run(soon, later);
        Assert.Equal(0, _lineups.Asked); // nobody follows either side yet

        await Subscribe(Endpoint, "Arsenal FC");
        await Run(soon, later);
        Assert.Equal(1, _lineups.Asked); // the later match is too far off
        Assert.Empty(_sender.Sent);

        _lineups.Out = true;
        await Run(soon, later);
        await Run(soon, later);
        Assert.Equal(["1-lineups"], SentEvents());
        Assert.Equal(2, _lineups.Asked); // not asked again once announced
    }

    [Fact]
    public void The_sender_wakes_when_lineups_fall_due()
    {
        // Kick-off in two hours: line-ups are worth asking about in 45 minutes
        var result = new PassResult(false, Now.AddHours(2), NextLineupsUtc: Now.AddMinutes(45));
        Assert.Equal(TimeSpan.FromMinutes(45), PushSenderService.NextWait(result, Now));
    }

    [Fact]
    public async Task Lineup_alerts_can_be_turned_off()
    {
        var soon = Match("TIMED") with { KickoffUtc = Now.AddMinutes(60) };
        await Run(soon);
        await Subscribe(Endpoint, "Arsenal FC");
        await using (var db = NewDb())
            await db.PushSubscriptions.ExecuteUpdateAsync(s => s.SetProperty(x => x.Lineups, false));

        _lineups.Out = true;
        await Run(soon);

        Assert.Empty(_sender.Sent);
        Assert.Equal(0, _lineups.Asked);
    }

    private async Task Subscribe(string endpoint, params string[] teams)
    {
        await using var db = NewDb();
        db.PushSubscriptions.Add(new PushSubscription
        {
            Id = Guid.NewGuid(), Endpoint = endpoint, P256dh = P256dh, Auth = Auth,
            Teams = string.Join('\n', teams), CreatedUtc = Now, UpdatedUtc = Now,
        });
        await db.SaveChangesAsync();
    }

    private async Task Run(params PushMatch[] matches)
    {
        await using var db = NewDb(); // a fresh context each time, like a new scope (or a restart)
        await Notifier(db).RunAsync("PL", matches, default);
    }

    private IEnumerable<string> SentEvents() => _sender.Sent.Select(s => s.Payload.GetProperty("tag").GetString()!);

    [Fact]
    public async Task First_run_after_deploy_records_matches_underway_or_over_without_sending()
    {
        await Subscribe(Endpoint, "Arsenal FC");

        await Run(Match("IN_PLAY", 1, 0, id: 1), Match("FINISHED", 2, 2, id: 2), Match("TIMED", id: 3));

        Assert.Empty(_sender.Sent);
        Assert.True(await NewDb().SentNotifications.AnyAsync(s => s.MatchId == 0 && s.Event == PushEvents.Seeded));

        // ...and a restart does not announce them either
        await Run(Match("IN_PLAY", 1, 0, id: 1), Match("FINISHED", 2, 2, id: 2), Match("TIMED", id: 3));
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task A_match_starting_after_seeding_sends_kickoff_goal_and_full_time_once_each()
    {
        await Subscribe(Endpoint, "Arsenal FC");
        await Run(Match("TIMED")); // seeds

        await Run(Match("IN_PLAY", 0, 0));
        await Run(Match("IN_PLAY", 1, 0));
        await Run(Match("IN_PLAY", 1, 0)); // same score again
        await Run(Match("FINISHED", 1, 0));

        Assert.Equal(["1-kickoff", "1-goal", "1-fullTime"], SentEvents());
        var goal = _sender.Sent[1].Payload;
        Assert.Equal("Goal for Arsenal!", goal.GetProperty("title").GetString());
        Assert.Equal("Arsenal 1-0 Chelsea", goal.GetProperty("body").GetString());
        Assert.Equal("/", goal.GetProperty("url").GetString());
        Assert.Equal(1, goal.GetProperty("matchId").GetInt32());
        Assert.Equal(["Arsenal FC", "Chelsea FC"], goal.GetProperty("teams").EnumerateArray().Select(t => t.GetString()));

        // A restart (new context, same database) sends nothing more
        await Run(Match("FINISHED", 1, 0));
        Assert.Equal(3, _sender.Sent.Count);
    }

    [Fact]
    public async Task Goals_name_the_scoring_side_and_each_new_score_is_announced()
    {
        await Subscribe(Endpoint, "Arsenal FC");
        await Run(Match("TIMED"));
        await Run(Match("IN_PLAY", 0, 0));
        await Run(Match("IN_PLAY", 0, 1));
        await Run(Match("IN_PLAY", 1, 1));

        var titles = _sender.Sent.Select(s => s.Payload.GetProperty("title").GetString()).ToList();
        Assert.Equal(["Kick-off", "Goal for Chelsea!", "Goal for Arsenal!"], titles);
        Assert.Equal("Arsenal 1-1 Chelsea", _sender.Sent[2].Payload.GetProperty("body").GetString());
    }

    [Fact]
    public async Task A_finished_match_without_a_score_waits_for_it()
    {
        await Subscribe(Endpoint, "Arsenal FC");
        await Run(Match("TIMED"));
        await Run(Match("IN_PLAY", 2, 0));
        await Run(Match("FINISHED"));
        Assert.DoesNotContain("1-fullTime", SentEvents());

        await Run(Match("FINISHED", 2, 0));
        Assert.Contains("1-fullTime", SentEvents());
    }

    [Fact]
    public async Task Only_followers_of_either_team_get_it_and_only_for_events_they_want()
    {
        await Subscribe("https://fcm.googleapis.com/a", "Chelsea FC");
        await Subscribe("https://fcm.googleapis.com/b", "Everton FC");
        await using (var db = NewDb())
        {
            db.PushSubscriptions.Add(new PushSubscription
            {
                Id = Guid.NewGuid(), Endpoint = "https://fcm.googleapis.com/c", P256dh = P256dh, Auth = Auth,
                Teams = "arsenal fc", Goal = false, CreatedUtc = Now, UpdatedUtc = Now,
            });
            await db.SaveChangesAsync();
        }

        await Run(Match("TIMED"));
        await Run(Match("IN_PLAY", 0, 0));
        await Run(Match("IN_PLAY", 1, 0));

        var byEndpoint = _sender.Sent.GroupBy(s => s.Sub.Endpoint).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(2, byEndpoint["https://fcm.googleapis.com/a"]);   // kick-off and goal
        Assert.Equal(1, byEndpoint["https://fcm.googleapis.com/c"]);   // kick-off only: goals are off
        Assert.False(byEndpoint.ContainsKey("https://fcm.googleapis.com/b"));
    }

    [Fact]
    public async Task A_stale_kickoff_is_recorded_but_not_announced()
    {
        await Subscribe(Endpoint, "Arsenal FC");
        await Run(Match("TIMED"));

        // The service was down: the match is found an hour in
        var late = Match("IN_PLAY", 1, 1) with { KickoffUtc = Now.AddHours(-1) };
        await Run(late);

        Assert.Empty(_sender.Sent);
        await Run(late with { HomeScore = 2 });
        Assert.Empty(_sender.Sent); // never announced the start, so no goals either: just the full time later
        await Run(late with { Status = "FINISHED", HomeScore = 2 });
        Assert.Equal(["1-fullTime"], SentEvents());
    }

    [Fact]
    public async Task Subscriptions_the_push_service_reports_gone_are_deleted()
    {
        await Subscribe("https://fcm.googleapis.com/dead", "Arsenal FC");
        await Subscribe("https://fcm.googleapis.com/alive", "Arsenal FC");
        _sender.GoneEndpoints.Add("https://fcm.googleapis.com/dead");

        await Run(Match("TIMED"));
        await Run(Match("IN_PLAY", 0, 0));

        var left = await NewDb().PushSubscriptions.Select(s => s.Endpoint).ToListAsync();
        Assert.Equal(["https://fcm.googleapis.com/alive"], left);
    }

    [Theory]
    [InlineData(404, true)]
    [InlineData(410, true)]
    [InlineData(500, false)]
    public async Task The_real_sender_treats_only_404_and_410_as_gone(int status, bool gone)
    {
        var handler = new StubHandler((HttpStatusCode)status);
        var options = new PushOptions(
            WebPush.VapidHelper.GenerateVapidKeys().PublicKey, null, "mailto:a@example.com", false, 30);
        var keys = WebPush.VapidHelper.GenerateVapidKeys();
        options = options with { PublicKey = keys.PublicKey, PrivateKey = keys.PrivateKey };
        var sender = new WebPushSender(new HttpClient(handler), options,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WebPushSender>.Instance);
        // A genuine P-256 key pair so the library can encrypt the payload
        var browser = WebPush.VapidHelper.GenerateVapidKeys();
        var sub = new PushSubscription
        {
            Id = Guid.NewGuid(), Endpoint = Endpoint, P256dh = browser.PublicKey, Auth = Auth,
        };

        var outcome = await sender.SendAsync(sub, "{}", default);

        Assert.Equal(gone ? PushOutcome.Gone : PushOutcome.Failed, outcome);
        Assert.StartsWith("WebPush ", handler.AuthorizationHeader); // the VAPID-signed token
    }

    private sealed class StubHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public string AuthorizationHeader { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            AuthorizationHeader = request.Headers.Authorization?.ToString() ?? string.Join(' ', request.Headers.Select(h => h.Key));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("") });
        }
    }

    [Fact]
    public void Polling_is_fast_only_while_a_match_is_on()
    {
        Assert.Equal(PushSenderService.LiveEvery, PushSenderService.NextWait(new PassResult(true, null), Now));
        Assert.Equal(PushSenderService.IdleAtMost, PushSenderService.NextWait(new PassResult(false, null), Now));
        Assert.Equal(TimeSpan.FromMinutes(4), PushSenderService.NextWait(new PassResult(false, Now.AddMinutes(5)), Now));
        Assert.Equal(PushSenderService.IdleAtMost, PushSenderService.NextWait(new PassResult(false, Now.AddDays(2)), Now));
    }
}
