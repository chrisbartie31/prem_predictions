using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Football;
using PremLeague.Api.History;
using PremLeague.Api.Leagues;
using PremLeague.Api.Predictions;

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

void UseFootballData(HttpClient client)
{
    client.BaseAddress = new Uri("https://api.football-data.org/v4/");
    client.DefaultRequestHeaders.Add("X-Auth-Token", apiKey ?? "");
}

builder.Services.AddHttpClient<IFixtureSource, FootballDataClient>(UseFootballData);
builder.Services.AddHttpClient<IStandingsSource, FootballDataClient>(UseFootballData);
builder.Services.AddHttpClient<IBadgeSource, FootballDataBadgeClient>(UseFootballData);
builder.Services.AddSingleton<BadgeCache>();
builder.Services.AddSingleton(PlayerPhotos.Load(builder.Configuration.GetValue("PlayerPhotos", true)));
builder.Services.AddHttpClient<IPlayerSource, FantasyPremierLeagueClient>(client =>
{
    client.BaseAddress = new Uri("https://fantasy.premierleague.com/api/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("TopCorner/1.0");
});
AddSnapshotCache<TableRow>(TimeSpan.FromMinutes(5));
AddSnapshotCache<Player>(TimeSpan.FromMinutes(30));
builder.Services.AddHttpClient<OpenFootballClient>(client =>
    client.BaseAddress = new Uri("https://raw.githubusercontent.com/"));
builder.Services.AddScoped<IHistorySource, HistorySource>();
AddSnapshotCache<HistoricMatch>(TimeSpan.FromDays(1)); // finished seasons don't change

// Fixtures, the table and player stats are public, so other front ends (the TopCorner app) may read them
const string publicData = "public-data";
builder.Services.AddCors(o => o.AddPolicy(publicData, p => p.AllowAnyOrigin().WithMethods("GET")));
builder.Services.AddScoped<FixtureImporter>();

if (FixtureSnapshots.CreateClient(builder.Configuration) is { } storage)
{
    builder.Services.AddSingleton(storage);
    builder.Services.AddScoped<FixtureSnapshots>();
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<PredictionService>();
builder.Services.AddScoped<LeagueService>();
// Sign-in tokens are encrypted with these keys. Keeping them in the database means a redeploy
// or restart on a host with a temporary disk doesn't sign everyone out.
builder.Services.AddDataProtection()
    .SetApplicationName("PremLeague")
    .PersistKeysToDbContext<LeagueDbContext>();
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

// The built web page from ../web
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseCors();

// The current gameweek by default, or ?gameweek=5
app.MapGet("/api/matches", async (int? gameweek, LeagueDbContext db, CancellationToken ct) =>
{
    gameweek ??= await Gameweeks.CurrentAsync(db, DateTime.UtcNow, ct);

    var matches = await db.Matches
        .Where(m => m.Gameweek == gameweek)
        .OrderBy(m => m.KickoffUtc).ThenBy(m => m.HomeTeam)
        .ToListAsync(ct);

    return Results.Ok(new { gameweek, matches });
}).RequireCors(publicData);

app.MapGet("/api/table", async (SnapshotCache<TableRow> cache, IStandingsSource source, CancellationToken ct) =>
    await cache.GetAsync(source.GetTableAsync, ct) is { } table
        ? Results.Ok(table)
        : Results.Problem("The league table isn't available right now.", statusCode: 503))
    .RequireCors(publicData);

app.MapGet("/api/players", async (SnapshotCache<Player> cache, IPlayerSource source, CancellationToken ct) =>
    await cache.GetAsync(source.GetPlayersAsync, ct) is { } players
        ? Results.Ok(players)
        : Results.Problem("Player stats aren't available right now.", statusCode: 503))
    .RequireCors(publicData);

app.MapHistoryEndpoints(publicData);

// Club crests for a competition, ?competition=PD for another league. ClubBadges=false sends none.
var clubBadges = app.Configuration.GetValue("ClubBadges", true);
app.MapGet("/api/badges", async (string? competition, BadgeCache cache, IBadgeSource source, CancellationToken ct) =>
{
    competition ??= "PL";
    if (!BadgeCache.Competitions.Contains(competition))
        return Results.NotFound();
    if (!clubBadges)
        return Results.Ok(new Snapshot<ClubBadge>(DateTime.UtcNow, []));

    return await cache.GetAsync(competition, source, ct) is { } badges
        ? Results.Ok(badges)
        : Results.Problem("Club badges aren't available right now.", statusCode: 503);
}).RequireCors(publicData);

// Sign-up and login: POST /api/auth/register, /api/auth/login, /api/auth/refresh
app.MapGroup("/api/auth").MapIdentityApi<AppUser>();
app.MapPlayerEndpoints();
app.MapLeagueEndpoints();

app.Run();

void AddSnapshotCache<T>(TimeSpan keepFor) =>
    builder.Services.AddSingleton(services => new SnapshotCache<T>(services.GetRequiredService<TimeProvider>(),
        services.GetRequiredService<ILogger<SnapshotCache<T>>>(), keepFor));
