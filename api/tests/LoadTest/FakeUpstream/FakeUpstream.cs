// Stands in for every outside feed while load testing, so no real service is called.
// Loaded with DOTNET_STARTUP_HOOKS=<path to this dll>; the server's own code is unchanged.
using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

[assembly: HostingStartup(typeof(LoadTest.FakeStartup))]

internal static class StartupHook
{
    public static void Initialize()
    {
        var self = Assembly.GetExecutingAssembly();
        AssemblyLoadContext.Default.Resolving += (_, name) => name.Name == self.GetName().Name ? self : null;
        Environment.SetEnvironmentVariable("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", self.GetName().Name);
    }
}

namespace LoadTest
{
    public sealed class FakeStartup : IHostingStartup
    {
        public void Configure(IWebHostBuilder builder) => builder.ConfigureServices(services =>
            services.ConfigureAll<HttpClientFactoryOptions>(o =>
                o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = new FakeFeeds())));
    }

    internal sealed class FakeFeeds : HttpMessageHandler
    {
        private static readonly int DelayMs = int.TryParse(Environment.GetEnvironmentVariable("FAKE_DELAY_MS"), out var ms) ? ms : 300;
        // Creating this file makes every feed hang, then fail, as during an outage
        private static readonly string? DownFile = Environment.GetEnvironmentVariable("FAKE_DOWN_FILE");
        private static readonly DateTime Now = DateTime.UtcNow;
        private static readonly string[] Teams = Enumerable.Range(1, 20).Select(i => $"Club {i:00} FC").ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!;
            Console.WriteLine($"UPSTREAM {url.Host}{url.PathAndQuery}");
            if (DownFile is not null && File.Exists(DownFile))
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            }

            await Task.Delay(DelayMs, ct);
            var body = Answer(url.Host, url.AbsolutePath, url.Query);
            return new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            {
                Content = new StringContent(body ?? "{}", Encoding.UTF8, "application/json"),
            };
        }

        private static string Json(object value) => JsonSerializer.Serialize(value);
        private static string Iso(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ssZ");

        private static string? Answer(string host, string path, string query)
        {
            if (host.Contains("football-data")) return FootballData(path);
            if (host.Contains("espn")) return Espn(path, query);
            if (host.Contains("fantasy")) return Fantasy();
            if (host.Contains("githubusercontent")) return OpenFootball(path);
            return null;
        }

        /// <summary>38 rounds of 10. Round 16 kicked off half an hour ago, so live scores are in play.</summary>
        private static IEnumerable<object> Season() =>
            from round in Enumerable.Range(1, 38)
            from i in Enumerable.Range(0, 10)
            let kickoff = Now.AddMinutes(-30).AddDays((round - 16) * 7)
            let over = round < 16
            select new
            {
                id = round * 100 + i,
                utcDate = Iso(kickoff),
                status = over ? "FINISHED" : round == 16 ? "IN_PLAY" : "TIMED",
                matchday = round,
                stage = "REGULAR_SEASON",
                homeTeam = new { name = Teams[i], shortName = Teams[i] },
                awayTeam = new { name = Teams[19 - i], shortName = Teams[19 - i] },
                score = new { fullTime = new { home = over ? (int?)(i % 4) : null, away = over ? (int?)(round % 3) : null } },
            };

        private static string? FootballData(string path)
        {
            var parts = path.Trim('/').Split('/');
            if (parts is [_, "matches", var id])
                return Json(new
                {
                    id = int.Parse(id), utcDate = Iso(Now.AddHours(-30)), status = "FINISHED",
                    competition = new { code = "PL" },
                    homeTeam = new { id = 1, name = Teams[0] }, awayTeam = new { id = 2, name = Teams[1] },
                    score = new { fullTime = new { home = 0, away = 0 } },
                });
            return parts.LastOrDefault() switch
            {
                "matches" => Json(new { matches = Season() }),
                "standings" => Json(new
                {
                    standings = new[] { new { type = "TOTAL", table = Teams.Select((t, i) => new
                    {
                        position = i + 1, team = new { name = t, shortName = t }, playedGames = 15, won = 8, draw = 3, lost = 4,
                        goalDifference = 10 - i, points = 40 - i,
                    }) } },
                }),
                "teams" => Json(new { teams = Teams.Select(t => new { name = t, shortName = t, crest = "https://example.test/c.png" }) }),
                "scorers" => Json(new { scorers = Enumerable.Range(1, 200).Select(i => new
                {
                    player = new { id = i, name = $"Player {i}", firstName = "P", lastName = $"{i}", section = "Offence" },
                    team = new { name = Teams[i % 20], shortName = Teams[i % 20] }, playedMatches = 15, goals = 30 - i % 30, assists = 2, penalties = 0,
                }) }),
                _ => null,
            };
        }

        private static object Event(long id, DateTime kickoff, int i) => new
        {
            id = $"{id}", date = Iso(kickoff),
            status = new { type = new { name = "STATUS_FIRST_HALF", state = "in", completed = false } },
            competitions = new[] { new { date = Iso(kickoff), status = new { type = new { name = "STATUS_FIRST_HALF", state = "in" } }, competitors = new[]
            {
                new { homeAway = "home", score = "1", team = new { displayName = Teams[i], shortDisplayName = Teams[i] } },
                new { homeAway = "away", score = "0", team = new { displayName = Teams[19 - i], shortDisplayName = Teams[19 - i] } },
            } } },
        };

        private static string? Espn(string path, string query)
        {
            var last = path.Split('/').Last();
            if (last == "scoreboard")
            {
                var day = System.Text.RegularExpressions.Regex.Match(query, @"dates=(\d{8})").Groups[1].Value;
                var date = day.Length == 8 ? DateTime.ParseExact(day, "yyyyMMdd", null) : Now.Date;
                var seed = Math.Abs((path + day).GetHashCode() % 100000);
                return Json(new
                {
                    leagues = new[] { new { calendar = Enumerable.Range(-20, 45).Select(w => Now.AddDays(w * 7).ToString("yyyy-MM-ddT07:00Z")) } },
                    events = Enumerable.Range(0, 10).Select(i => Event(seed * 100L + i, date.AddHours(Now.Hour).AddMinutes(Now.Minute - 30), i)),
                });
            }

            if (last == "standings")
                return Json(new { children = new[] { new { standings = new { entries = Teams.Select((t, i) => new
                {
                    team = new { displayName = t, shortDisplayName = t },
                    stats = new[] { new { name = "rank", value = i + 1 }, new { name = "points", value = 40 - i },
                        new { name = "gamesPlayed", value = 15 }, new { name = "wins", value = 8 }, new { name = "ties", value = 3 },
                        new { name = "losses", value = 4 }, new { name = "pointDifferential", value = 10 - i } },
                }) } } } });
            if (last == "teams")
                return Json(new { sports = new[] { new { leagues = new[] { new { teams = Teams.Select(t => new { team = new
                    { displayName = t, shortDisplayName = t, logos = new[] { new { href = "https://example.test/c.png" } } } }) } } } } });
            if (last == "statistics")
                return Json(new { stats = Array.Empty<object>() });
            if (last == "summary")
                return Json(new { header = new { league = new { slug = "eng.3" }, competitions = new[] { new { date = Iso(Now.AddMinutes(-30)),
                    status = new { type = new { name = "STATUS_FIRST_HALF", state = "in" } }, competitors = new[]
                    {
                        new { homeAway = "home", score = "1", team = new { displayName = Teams[0] } },
                        new { homeAway = "away", score = "0", team = new { displayName = Teams[1] } },
                    } } } } });
            return null;
        }

        private static string Fantasy() => Json(new
        {
            teams = Teams.Select((t, i) => new { id = i + 1, name = t }),
            element_types = new[] { new { id = 1, singular_name_short = "MID" } },
            elements = Enumerable.Range(1, 800).Select(i => new
            {
                id = i, web_name = $"Player {i}", first_name = "First", second_name = $"Second {i}", team = i % 20 + 1,
                element_type = 1, status = "a", news = "", minutes = 900, starts = 10, goals_scored = i % 20, assists = i % 9,
                expected_goals = "1.20", expected_assists = "0.80", clean_sheets = 3, goals_conceded = 9, saves = 0,
                yellow_cards = 1, red_cards = 0, total_points = i % 150, code = 1000 + i,
            }),
        });

        private static string OpenFootball(string path)
        {
            if (path.EndsWith(".json"))
                return Json(new { matches = Enumerable.Range(0, 380).Select(i => new
                    { date = "2015-09-01", team1 = Teams[i % 20], team2 = Teams[(i + 1 + i / 20) % 20], score = new { ft = new[] { i % 4, i % 3 } } }) });
            return "Sat Aug 15\n" + string.Join("\n", Enumerable.Range(0, 380).Select(i =>
                $"  15:00  {Teams[i % 20]}  {i % 4}-{i % 3}  {Teams[(i + 1 + i / 20) % 20]}"));
        }
    }
}
