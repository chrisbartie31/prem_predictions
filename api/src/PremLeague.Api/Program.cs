using Microsoft.AspNetCore.DataProtection;
using PremLeague.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.HttpOverrides;
using PremLeague.Api.Accounts;
using PremLeague.Api.Competitions;
using PremLeague.Api.Competitions.Espn;
using PremLeague.Api.Data;
using PremLeague.Api.Football;
using PremLeague.Api.Games;
using PremLeague.Api.History;
using PremLeague.Api.Leagues;
using PremLeague.Api.MatchDetail;
using PremLeague.Api.Predictions;
using PremLeague.Api.Push;

if (PushSetup.TryRunCommand(args)) return; // generate-vapid-keys

// Locally, pick up the Neon credentials that `neon env pull` writes to the project root
if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development"
    && NeonConfig.FindEnvFile(Directory.GetCurrentDirectory()) is { } envFile)
    NeonConfig.LoadEnvFile(envFile);

var builder = WebApplication.CreateBuilder(args);

// Neon's DATABASE_URL (pooled) wins over the local database in appsettings.json
var databaseUrl = builder.Configuration["DATABASE_URL"];
var connectionString = string.IsNullOrEmpty(databaseUrl)
    ? builder.Configuration.GetConnectionString("League")
    : NeonConfig.ToNpgsql(databaseUrl);

builder.Services.AddDbContext<LeagueDbContext>(o =>
    o.UseNpgsql(connectionString));

var apiKey = builder.Configuration["FootballData:ApiKey"];
// Without this a feed that stops answering holds requests for 100 seconds, longer than the app waits
var feedTimeout = TimeSpan.FromSeconds(20);

void UseFootballData(HttpClient client)
{
    client.BaseAddress = new Uri("https://api.football-data.org/v4/");
    client.DefaultRequestHeaders.Add("X-Auth-Token", apiKey ?? "");
    client.Timeout = feedTimeout;
}

builder.Services.AddHttpClient<IFixtureSource, FootballDataClient>(UseFootballData);
builder.Services.AddHttpClient<IStandingsSource, FootballDataClient>(UseFootballData);
builder.Services.AddHttpClient<ICompetitionSource, FootballDataClient>(UseFootballData);
builder.Services.AddSingleton(typeof(CompetitionCache<>));
builder.Services.AddHttpClient<ICompetitionPlayerSource, FootballDataClient>(UseFootballData);
builder.Services.AddSingleton<CompetitionPlayerCache>();
builder.Services.AddHttpClient<IBadgeSource, FootballDataBadgeClient>(UseFootballData);
builder.Services.AddSingleton<BadgeCache>();
builder.Services.AddSingleton(PlayerPhotos.Load(builder.Configuration["PlayerPhotos"] ?? "official"));
builder.Services.AddHttpClient<IPlayerSource, FantasyPremierLeagueClient>(client =>
{
    client.BaseAddress = new Uri("https://fantasy.premierleague.com/api/");
    client.Timeout = feedTimeout;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("TopCorner/1.0");
});
AddSnapshotCache<TableRow>(TimeSpan.FromMinutes(5));
AddSnapshotCache<Player>(TimeSpan.FromMinutes(30));
builder.Services.AddHttpClient<OpenFootballClient>(client =>
{
    client.BaseAddress = new Uri("https://raw.githubusercontent.com/");
    client.Timeout = feedTimeout;
});
builder.Services.AddScoped<IHistorySource, HistorySource>();
AddSnapshotCache<HistoricMatch>(TimeSpan.FromDays(1)); // finished seasons don't change

// Fixtures, the table and player stats are public, so other front ends (the TopCorner app) may read them
const string publicData = "public-data";
builder.Services.AddCors(o => o.AddPolicy(publicData, p => p.AllowAnyOrigin().WithMethods("GET")));
// The app also signs players in from its own address. Tokens travel in a header, never a cookie,
// so another site can't act as someone who is signed in.
const string signedInApp = "signed-in-app";
builder.Services.AddCors(o => o.AddPolicy(signedInApp, p => p.AllowAnyOrigin()
    .WithMethods("GET", "POST", "PUT", "DELETE").WithHeaders("Authorization", "Content-Type")));
builder.Services.AddScoped<FixtureImporter>();
// The busiest public answers that cost real work are reused for a few seconds, so a crowd costs
// one database read instead of one each. Signed-in requests are never cached.
builder.Services.AddOutputCache(o =>
{
    o.AddPolicy(CachedAnswers.Policy, p => p.Expire(TimeSpan.FromSeconds(5)));
    o.SizeLimit = 20 * 1024 * 1024;
});
builder.Services.AddMatchDetail();
builder.Services.AddHttpClient<IEspnLeagues, EspnLeagueClient>(client =>
{
    client.BaseAddress = new Uri("https://site.api.espn.com/apis/site/v2/sports/soccer/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("TopCorner/1.0");
    client.Timeout = TimeSpan.FromSeconds(10);
});
// ESPN's headshots aren't licensed to us, so they stay off unless EspnPhotos is set to true
builder.Services.AddSingleton(services => new EspnCompetitionService(services.GetRequiredService<IEspnLeagues>(),
    services.GetRequiredService<TimeProvider>(), builder.Configuration.GetValue("EspnPhotos", false)));

if (FixtureSnapshots.CreateClient(builder.Configuration) is { } storage)
{
    builder.Services.AddSingleton(storage);
    builder.Services.AddScoped<FixtureSnapshots>();
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<PredictionService>();
builder.Services.AddScoped<LeagueService>();
builder.Services.AddScoped<LastOneStandingService>();
builder.Services.AddPush(builder.Configuration);
// Sign-in tokens are encrypted with these keys. Keeping them in the database means a redeploy
// or restart on a host with a temporary disk doesn't sign everyone out.
builder.Services.AddDataProtection()
    .SetApplicationName("PremLeague")
    .PersistKeysToDbContext<LeagueDbContext>();
builder.Services.AddAccountServices(builder.Configuration);
builder.Services.AddAuthorization();
builder.Services
    .AddIdentityApiEndpoints<AppUser>(o => o.User.RequireUniqueEmail = true)
    .AddEntityFrameworkStores<LeagueDbContext>();

if (!string.IsNullOrWhiteSpace(apiKey))
    builder.Services.AddHostedService<FixtureSyncService>();

var app = builder.Build();

if (string.IsNullOrWhiteSpace(apiKey))
    app.Logger.LogWarning("FootballData:ApiKey is not set, so no fixtures will be imported. See README.md.");

// Fine for a single instance; run migrations as a deploy step if you ever scale out
// Migrations need a direct connection, not Neon's pooled one
var directUrl = app.Configuration["DATABASE_URL_UNPOOLED"];
var migrationOptions = new DbContextOptionsBuilder<LeagueDbContext>()
    .UseNpgsql(string.IsNullOrEmpty(directUrl) ? connectionString : NeonConfig.ToNpgsql(directUrl))
    .Options;
await using (var db = new LeagueDbContext(migrationOptions))
    await db.Database.MigrateAsync();

// For the host's health check. Deliberately doesn't touch the database, so it can't keep it awake.
app.MapGet("/healthz", () => "ok");

// Behind Render's proxy: the client's address (for rate limits) is the one the proxy appended
var forwarded = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
};
forwarded.KnownNetworks.Clear();
forwarded.KnownProxies.Clear();
app.UseForwardedHeaders(forwarded);

// The built web page from ../web
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseCors();
// Must come after CORS, or the browser's permission check is refused for having no token
app.UseAuthentication();
app.UseAuthorization();
app.UseOutputCache();

// The current gameweek by default, or ?gameweek=5
app.MapGet("/api/matches", async (int? gameweek, LeagueDbContext db, LiveScores live, CancellationToken ct) =>
{
    gameweek ??= await Gameweeks.CurrentAsync(db, DateTime.UtcNow, ct);

    var matches = await db.Matches.AsNoTracking()
        .Where(m => m.Gameweek == gameweek)
        .OrderBy(m => m.KickoffUtc).ThenBy(m => m.HomeTeam)
        .ToListAsync(ct);
    await live.ApplyAsync(matches, ct);

    return Results.Ok(new { gameweek, matches });
}).RequireCors(publicData).CacheOutput(CachedAnswers.Policy);

app.MapGet("/api/table", async (SnapshotCache<TableRow> cache, IStandingsSource source, CancellationToken ct) =>
    await cache.GetAsync(source.GetTableAsync, ct) is { } table
        ? Results.Ok(table)
        : Results.Problem("The league table isn't available right now.", statusCode: 503))
    .RequireCors(publicData);

app.MapGet("/api/players", async (SnapshotCache<Player> cache, IPlayerSource source, CancellationToken ct) =>
    await cache.GetAsync(source.GetPlayersAsync, ct) is { } players
        ? Results.Ok(players)
        : Results.Problem("Player stats aren't available right now.", statusCode: 503))
    .RequireCors(publicData).CacheOutput(CachedAnswers.Policy);

app.MapHistoryEndpoints(publicData);

// Club crests for a competition, ?competition=PD for another league. ClubBadges=false sends none.
var clubBadges = app.Configuration.GetValue("ClubBadges", true);
app.MapGet("/api/badges", async (string? competition, BadgeCache cache, IBadgeSource footballData,
    EspnCompetitionService espn, CancellationToken ct) =>
{
    competition ??= "PL";
    var fromEspn = EspnCatalog.Find(competition);
    if (fromEspn is null && !BadgeCache.Competitions.Contains(competition))
        return Results.NotFound();
    IBadgeSource source = fromEspn is null ? footballData : espn;
    competition = fromEspn?.Code ?? competition;
    if (!clubBadges)
        return Results.Ok(new Snapshot<ClubBadge>(DateTime.UtcNow, []));

    return await cache.GetAsync(competition, source, ct) is { } badges
        ? Results.Ok(badges)
        : Results.Problem("Club badges aren't available right now.", statusCode: 503);
}).RequireCors(publicData);

// Other leagues, read from football-data.org when asked and never stored
app.MapCompetitionEndpoints(publicData);
app.MapMatchDetailEndpoints(publicData);
app.MapCompetitionPlayerEndpoints(publicData);

// Sign-up and login: POST /api/auth/register, /api/auth/login, /api/auth/refresh
var accounts = app.MapGroup("").RequireCors(signedInApp);
accounts.MapGroup("/api/auth").LimitSignUps().MapIdentityApi<AppUser>();
accounts.MapAccountEndpoints();
accounts.MapPlayerEndpoints();
accounts.MapSettingsEndpoints();
accounts.MapLeagueEndpoints();
accounts.MapLastOneStandingEndpoints();
app.MapPushEndpoints(signedInApp);

app.Run();

void AddSnapshotCache<T>(TimeSpan keepFor) =>
    builder.Services.AddSingleton(services => new SnapshotCache<T>(services.GetRequiredService<TimeProvider>(),
        services.GetRequiredService<ILogger<SnapshotCache<T>>>(), keepFor));
