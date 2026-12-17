using System.Text.Json;
using System.Text.Json.Serialization;
using PremLeague.Api.Football;

namespace PremLeague.Api.MatchDetail;

public static class MatchDetailEndpoints
{
    // Parts nobody could supply are left out rather than sent as null
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void AddMatchDetail(this IServiceCollection services)
    {
        services.AddSingleton<RateGate>(s => new RateGate(s.GetRequiredService<TimeProvider>()));
        services.AddHttpClient<IFootballDataMatches, FootballDataMatchClient>((s, client) =>
        {
            client.BaseAddress = new Uri("https://api.football-data.org/v4/");
            client.DefaultRequestHeaders.Add("X-Auth-Token", s.GetRequiredService<IConfiguration>()["FootballData:ApiKey"] ?? "");
        });
        services.AddHttpClient<IEspnMatches, EspnClient>(client =>
        {
            client.BaseAddress = new Uri("https://site.api.espn.com/apis/site/v2/sports/soccer/");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TopCorner/1.0");
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddSingleton<MatchDetailService>();
    }

    /// <summary>GET /api/matches/{id}/detail and /api/competitions/{code}/matches/{id}/detail</summary>
    public static void MapMatchDetailEndpoints(this WebApplication app, string corsPolicy)
    {
        // ESPN-only competitions have no football-data.org match to look up, so don't spend a request asking
        app.MapGet("/api/matches/{id:int}/detail", (int id, MatchDetailService service, CancellationToken ct) =>
            id >= Competitions.Espn.EspnCompetitionParser.IdOffset
                ? Task.FromResult(Results.NotFound())
                : Detail(service, id, null, ct)).RequireCors(corsPolicy);

        app.MapGet("/api/competitions/{code}/matches/{id:int}/detail",
            (string code, int id, MatchDetailService service, CancellationToken ct) =>
                BadgeCache.Competitions.Contains(code)
                    ? Detail(service, id, code, ct)
                    : Task.FromResult(Results.NotFound())).RequireCors(corsPolicy);
    }

    private static async Task<IResult> Detail(MatchDetailService service, int id, string? code, CancellationToken ct)
    {
        var result = await service.GetAsync(id, ct);
        return result switch
        {
            { Outcome: DetailOutcome.Found, Detail: { } d } when code is null || d.Competition == code =>
                Results.Json(d, Json),
            { Outcome: DetailOutcome.Unavailable } =>
                Results.Problem("Match details aren't available right now. Try again in a minute.", statusCode: 503),
            _ => Results.NotFound(),
        };
    }
}
