using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.Football;
using PremLeague.Api.Leagues;
using PremLeague.Api.Predictions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<LeagueDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("League")));

var apiKey = builder.Configuration["FootballData:ApiKey"];

builder.Services.AddHttpClient<IFixtureSource, FootballDataClient>(client =>
{
    client.BaseAddress = new Uri("https://api.football-data.org/v4/");
    client.DefaultRequestHeaders.Add("X-Auth-Token", apiKey ?? "");
});
builder.Services.AddScoped<FixtureImporter>();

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
using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<LeagueDbContext>().Database.MigrateAsync();

// For the host's health check. Deliberately doesn't touch the database, so it can't keep it awake.
app.MapGet("/healthz", () => "ok");

// The built web page from ../web
app.UseDefaultFiles();
app.UseStaticFiles();

// The current gameweek by default, or ?gameweek=5
app.MapGet("/api/matches", async (int? gameweek, LeagueDbContext db, CancellationToken ct) =>
{
    gameweek ??= await Gameweeks.CurrentAsync(db, DateTime.UtcNow, ct);

    var matches = await db.Matches
        .Where(m => m.Gameweek == gameweek)
        .OrderBy(m => m.KickoffUtc).ThenBy(m => m.HomeTeam)
        .ToListAsync(ct);

    return Results.Ok(new { gameweek, matches });
});

// Sign-up and login: POST /api/auth/register, /api/auth/login, /api/auth/refresh
app.MapGroup("/api/auth").MapIdentityApi<AppUser>();
app.MapPlayerEndpoints();
app.MapLeagueEndpoints();

app.Run();
