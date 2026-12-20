using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PremLeague.Api.Accounts;
using PremLeague.Api.Data;
using PremLeague.Api.Games;
using PremLeague.Api.Leagues;
using PremLeague.Api.Predictions;

namespace PremLeague.Tests;

/// <summary>The account endpoints over real HTTP (in memory), with the same Identity set-up as the app.</summary>
public sealed class AccountApiTests : IAsyncLifetime
{
    private const string Password = "Passw0rd!x";
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeClock _clock = new() { Now = new DateTime(2026, 8, 20, 12, 0, 0, DateTimeKind.Utc) };
    private readonly FakeEmail _email = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    private sealed class FakeClock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class FakeEmail : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            lock (Sent) Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    public async Task InitializeAsync()
    {
        _connection.Open();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["App:Url"] = "https://app.test" });
        builder.Services.AddDbContext<LeagueDbContext>(o => o.UseSqlite(_connection));
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddScoped<LeagueService>();
        builder.Services.AddScoped<LastOneStandingService>();
        builder.Services.AddScoped<PredictionService>();
        builder.Services.AddAuthorization();
        builder.Services.AddIdentityApiEndpoints<AppUser>(o => o.User.RequireUniqueEmail = true)
            .AddEntityFrameworkStores<LeagueDbContext>();
        builder.Services.AddAccountServices(builder.Configuration);
        builder.Services.RemoveAll<IEmailSender>();
        builder.Services.AddSingleton<IEmailSender>(_email);

        _app = builder.Build();
        using (var scope = _app.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<LeagueDbContext>().Database.EnsureCreated();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapGroup("/api/auth").LimitSignUps().MapIdentityApi<AppUser>();
        _app.MapAccountEndpoints();
        _app.MapPlayerEndpoints();
        _app.MapSettingsEndpoints();
        _app.MapLeagueEndpoints();
        _app.MapLastOneStandingEndpoints();
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _connection.Dispose();
    }

    [Fact]
    public async Task One_address_can_only_create_so_many_accounts_an_hour()
    {
        Task<HttpResponseMessage> SignUp(int i) =>
            _http.PostAsJsonAsync("/api/auth/register", new { email = $"crowd{i}@example.test", password = Password });
        for (var i = 0; i < AccountEndpoints.SignUpsPerHour; i++)
            Assert.Equal(HttpStatusCode.OK, (await SignUp(i)).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignUp(1000)).StatusCode);
        // Signing in is not a sign-up
        await Login("crowd0@example.test", Password);

        _clock.Now = _clock.Now.AddHours(1);
        Assert.Equal(HttpStatusCode.OK, (await SignUp(1001)).StatusCode);
    }

    [Fact]
    public async Task Clubs_and_alerts_are_kept_for_each_account_and_go_with_it()
    {
        var ann = await Register("ann@example.test", "Ann");
        var bob = await Register("bob@example.test", "Bob");
        async Task<JsonElement> Saved(Session who) =>
            await (await Send(HttpMethod.Get, "/api/me/settings", who)).Content.ReadFromJsonAsync<JsonElement>();

        Assert.False((await Saved(ann)).GetProperty("saved").GetBoolean());

        var mine = new
        {
            teams = new[] { new { team = "Arsenal FC", league = "PL", names = new[] { "Arsenal" } } },
            matches = new[] { new { competition = "PL", id = 7, kickoffUtc = "2026-08-22T14:00:00Z" } },
            alerts = true,
        };
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Put, "/api/me/settings", ann, mine)).StatusCode);

        var saved = await Saved(ann);
        Assert.Equal("Arsenal FC", saved.GetProperty("teams")[0].GetProperty("team").GetString());
        Assert.Equal(7, saved.GetProperty("matches")[0].GetProperty("id").GetInt32());
        Assert.True(saved.GetProperty("alerts").GetBoolean());
        Assert.False((await Saved(bob)).GetProperty("saved").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Delete, "/api/me", ann, new { password = Password })).StatusCode);
        using var scope = _app.Services.CreateScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<LeagueDbContext>().UserSettings.CountAsync());
    }

    [Fact]
    public async Task Invalid_settings_are_refused()
    {
        var ann = await Register("ann@example.test", "Ann");
        var club = new { team = "Arsenal FC", league = "PL" };
        object[] wrong =
        [
            new { },
            new { teams = new[] { new { team = "", league = "PL" } }, matches = Array.Empty<object>() },
            new { teams = new[] { new { team = "Arsenal FC", league = "XX" } }, matches = Array.Empty<object>() },
            new { teams = Enumerable.Repeat(club, 31), matches = Array.Empty<object>() },
            new { teams = Array.Empty<object>(), matches = new[] { new { competition = "PL", id = 0 } } },
        ];

        foreach (var body in wrong)
            Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Put, "/api/me/settings", ann, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/me/settings")).StatusCode);
    }

    // ---- helpers ----

    private record Session(string Access, string Refresh);

    private async Task<Session> Register(string email, string name)
    {
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/api/auth/register", new { email, password = Password })).StatusCode);
        var session = await Login(email, Password);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Put, "/api/me", session, new { displayName = name })).StatusCode);
        return session;
    }

    private async Task<Session> Login(string email, string password)
    {
        var response = await _http.PostAsJsonAsync("/api/auth/login", new { email, password });
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new Session(json.GetProperty("accessToken").GetString()!, json.GetProperty("refreshToken").GetString()!);
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string url, Session session, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return _http.SendAsync(request);
    }

    private async Task<int> CreateLeague(Session session, string name = "Friends")
    {
        var response = await Send(HttpMethod.Post, "/api/leagues", session, new { name });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private async Task<string> JoinCode(Session session, int leagueId)
    {
        var all = await (await Send(HttpMethod.Get, "/api/leagues", session)).Content.ReadFromJsonAsync<JsonElement>();
        return all.EnumerateArray().Single(l => l.GetProperty("id").GetInt32() == leagueId).GetProperty("joinCode").GetString()!;
    }

    private async Task Join(Session session, string code) =>
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, "/api/leagues/join", session, new { code })).StatusCode);

    private async Task<HttpResponseMessage> Forgot(string email)
    {
        var response = await _http.PostAsJsonAsync("/api/auth/forgot-password", new { email });
        await _app.Services.GetRequiredService<BackgroundWork>().WhenIdleAsync();
        return response;
    }

    private string TokenFromLastEmail()
    {
        var text = _email.Sent[^1].Text;
        var start = text.IndexOf("token=", StringComparison.Ordinal) + "token=".Length;
        return text[start..].Split(['\n', '\r', ' ', '"'])[0];
    }

    // ---- forgot password ----

    [Fact]
    public async Task Forgot_password_answers_the_same_whether_or_not_there_is_an_account()
    {
        await Register("ann@test.com", "Ann");

        var known = await Forgot("ann@test.com");
        var unknown = await Forgot("nobody@test.com");

        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        var mail = Assert.Single(_email.Sent);
        Assert.Equal("ann@test.com", mail.To);
        Assert.StartsWith("https://app.test/reset-password?token=", mail.Text.Split('\n').First(l => l.StartsWith("https")));
    }

    [Fact]
    public async Task The_reset_token_is_stored_only_as_a_hash_and_expires_in_an_hour()
    {
        await Register("ann@test.com", "Ann");
        await Forgot("ann@test.com");
        var token = TokenFromLastEmail();

        using var scope = _app.Services.CreateScope();
        var stored = Assert.Single(await scope.ServiceProvider.GetRequiredService<LeagueDbContext>().PasswordResetTokens.ToListAsync());
        Assert.NotEqual(token, stored.TokenHash);
        Assert.DoesNotContain(token, stored.TokenHash);
        Assert.Equal(stored.CreatedUtc.AddHours(1), stored.ExpiresUtc);
    }

    [Fact]
    public async Task Forgot_password_is_limited_per_address_without_giving_the_account_away()
    {
        await Register("ann@test.com", "Ann");

        for (var i = 0; i < 6; i++)
            Assert.Equal(HttpStatusCode.OK, (await Forgot("ann@test.com")).StatusCode);
        Assert.Equal(3, _email.Sent.Count);

        // Still the same answer for an address that has no account
        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.OK, (await Forgot("nobody@test.com")).StatusCode);
    }

    [Fact]
    public async Task Forgot_password_is_limited_per_ip()
    {
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++)
            statuses.Add((await Forgot($"person{i}@test.com")).StatusCode);

        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Forgot_password_needs_an_address()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Forgot("  ")).StatusCode);
    }

    // ---- reset password ----

    private Task<HttpResponseMessage> Reset(string token, string password) =>
        _http.PostAsJsonAsync("/api/auth/reset-password", new { token, password });

    [Fact]
    public async Task A_valid_link_sets_a_new_password_once_and_ends_every_sign_in()
    {
        var old = await Register("ann@test.com", "Ann");
        await Forgot("ann@test.com");
        var token = TokenFromLastEmail();

        Assert.Equal(HttpStatusCode.NoContent, (await Reset(token, "NewPassw0rd!")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsJsonAsync("/api/auth/login", new { email = "ann@test.com", password = Password })).StatusCode);
        await Login("ann@test.com", "NewPassw0rd!");
        // The refresh token from before the reset no longer works
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = old.Refresh })).StatusCode);

        // Reusing the link fails
        Assert.Equal(HttpStatusCode.BadRequest, (await Reset(token, "Another1Passw0rd!")).StatusCode);
        await Login("ann@test.com", "NewPassw0rd!");
    }

    [Fact]
    public async Task A_refresh_token_works_before_a_reset()
    {
        var session = await Register("ann@test.com", "Ann");
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = session.Refresh })).StatusCode);
    }

    [Fact]
    public async Task An_expired_link_is_refused()
    {
        await Register("ann@test.com", "Ann");
        await Forgot("ann@test.com");
        var token = TokenFromLastEmail();

        _clock.Now = _clock.Now.AddMinutes(61);

        var response = await Reset(token, "NewPassw0rd!");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await Login("ann@test.com", Password);
    }

    [Fact]
    public async Task A_link_still_works_just_inside_the_hour()
    {
        await Register("ann@test.com", "Ann");
        await Forgot("ann@test.com");
        var token = TokenFromLastEmail();

        _clock.Now = _clock.Now.AddMinutes(59);

        Assert.Equal(HttpStatusCode.NoContent, (await Reset(token, "NewPassw0rd!")).StatusCode);
    }

    [Fact]
    public async Task A_made_up_token_is_refused()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Reset("not-a-real-token", "NewPassw0rd!")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/auth/reset-password", new { token = "", password = "x" })).StatusCode);
    }

    [Fact]
    public async Task A_weak_password_is_refused_and_the_link_stays_usable()
    {
        await Register("ann@test.com", "Ann");
        await Forgot("ann@test.com");
        var token = TokenFromLastEmail();

        var weak = await Reset(token, "short");
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Contains("errors", await weak.Content.ReadAsStringAsync());
        await Login("ann@test.com", Password);

        Assert.Equal(HttpStatusCode.NoContent, (await Reset(token, "NewPassw0rd!")).StatusCode);
    }

    [Fact]
    public async Task Asking_again_replaces_the_earlier_link()
    {
        await Register("ann@test.com", "Ann");
        await Forgot("ann@test.com");
        var first = TokenFromLastEmail();
        await Forgot("ann@test.com");
        var second = TokenFromLastEmail();

        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.BadRequest, (await Reset(first, "NewPassw0rd!")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Reset(second, "NewPassw0rd!")).StatusCode);
    }

    [Fact]
    public async Task Guessing_with_one_token_is_limited()
    {
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++)
            statuses.Add((await Reset("guess", "NewPassw0rd!")).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    // ---- leave and delete a league ----

    [Fact]
    public async Task A_member_can_leave_and_the_owner_cannot_while_others_remain()
    {
        var ann = await Register("ann@test.com", "Ann");
        var ben = await Register("ben@test.com", "Ben");
        var id = await CreateLeague(ann);
        await Join(ben, await JoinCode(ann, id));

        var blocked = await Send(HttpMethod.Delete, $"/api/leagues/{id}/members/me", ann);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("Delete the league", await blocked.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/leagues/{id}/members/me", ben)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Delete, $"/api/leagues/{id}/members/me", ben)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"/api/leagues/{id}/leaderboard", ben)).StatusCode);

        // Alone now, the owner can leave, and that deletes the league
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/leagues/{id}/members/me", ann)).StatusCode);
        Assert.Empty((await (await Send(HttpMethod.Get, "/api/leagues", ann)).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
    }

    [Fact]
    public async Task The_older_membership_route_follows_the_same_rules()
    {
        var ann = await Register("ann@test.com", "Ann");
        var ben = await Register("ben@test.com", "Ben");
        var id = await CreateLeague(ann);
        await Join(ben, await JoinCode(ann, id));

        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Delete, $"/api/leagues/{id}/membership", ann)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/leagues/{id}/membership", ben)).StatusCode);
    }

    [Fact]
    public async Task Only_the_owner_can_delete_a_league()
    {
        var ann = await Register("ann@test.com", "Ann");
        var ben = await Register("ben@test.com", "Ben");
        var cat = await Register("cat@test.com", "Cat");
        var id = await CreateLeague(ann);
        await Join(ben, await JoinCode(ann, id));

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Delete, $"/api/leagues/{id}", ben)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Delete, $"/api/leagues/{id}", cat)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Delete, "/api/leagues/9999", ann)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.DeleteAsync($"/api/leagues/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/leagues/{id}", ann)).StatusCode);
        Assert.Empty((await (await Send(HttpMethod.Get, "/api/leagues", ben)).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
    }

    [Fact]
    public async Task Deleting_a_league_removes_its_picks()
    {
        var ann = await Register("ann@test.com", "Ann");
        var id = await CreateLeague(ann);
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LeagueDbContext>();
            db.LastOneStandingPicks.Add(new LastOneStandingPick { LeagueId = id, UserId = (await db.Users.SingleAsync()).Id, Gameweek = 1, Team = "Reds" });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/leagues/{id}", ann)).StatusCode);

        using var check = _app.Services.CreateScope();
        Assert.Empty(await check.ServiceProvider.GetRequiredService<LeagueDbContext>().LastOneStandingPicks.ToListAsync());
    }

    // ---- delete account ----

    [Fact]
    public async Task Deleting_the_account_needs_the_right_password()
    {
        var ann = await Register("ann@test.com", "Ann");

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Delete, "/api/me", ann, new { password = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Delete, "/api/me", ann, new { password = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/me") { Content = JsonContent.Create(new { password = Password }) })).StatusCode);
        await Login("ann@test.com", Password);
    }

    [Fact]
    public async Task Deleting_the_account_removes_the_player_and_ends_their_sign_in()
    {
        var ann = await Register("ann@test.com", "Ann");
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LeagueDbContext>();
            var user = await db.Users.SingleAsync();
            db.Matches.Add(new Match { Id = 1, Gameweek = 1, KickoffUtc = _clock.Now.AddDays(5), Status = "TIMED", HomeTeam = "Reds", AwayTeam = "Blues" });
            db.Predictions.Add(new Prediction { UserId = user.Id, MatchId = 1, HomeGoals = 1, AwayGoals = 0, UpdatedUtc = _clock.Now });
            await db.SaveChangesAsync();
        }
        await Forgot("ann@test.com");

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, "/api/me", ann, new { password = Password })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsJsonAsync("/api/auth/login", new { email = "ann@test.com", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = ann.Refresh })).StatusCode);
        using var check = _app.Services.CreateScope();
        var after = check.ServiceProvider.GetRequiredService<LeagueDbContext>();
        Assert.Empty(await after.Users.ToListAsync());
        Assert.Empty(await after.Predictions.ToListAsync());
        Assert.Empty(await after.PasswordResetTokens.ToListAsync());
    }

    [Fact]
    public async Task A_league_owned_by_a_deleted_account_goes_to_the_longest_standing_member()
    {
        var ann = await Register("ann@test.com", "Ann");
        var ben = await Register("ben@test.com", "Ben");
        var cat = await Register("cat@test.com", "Cat");
        var id = await CreateLeague(ann);
        var code = await JoinCode(ann, id);
        _clock.Now = _clock.Now.AddMinutes(10);
        await Join(cat, code);
        _clock.Now = _clock.Now.AddMinutes(10);
        await Join(ben, code);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, "/api/me", ann, new { password = Password })).StatusCode);

        // Cat joined before Ben, so Cat owns it now
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Delete, $"/api/leagues/{id}", ben)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/leagues/{id}", cat)).StatusCode);
    }

    [Fact]
    public async Task A_league_nobody_else_is_in_goes_with_the_account_and_other_leagues_stay()
    {
        var ann = await Register("ann@test.com", "Ann");
        var ben = await Register("ben@test.com", "Ben");
        var alone = await CreateLeague(ann, "Alone");
        var shared = await CreateLeague(ben, "Shared");
        await Join(ann, await JoinCode(ben, shared));

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, "/api/me", ann, new { password = Password })).StatusCode);

        var left = (await (await Send(HttpMethod.Get, "/api/leagues", ben)).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        var only = Assert.Single(left);
        Assert.Equal(shared, only.GetProperty("id").GetInt32());
        Assert.Equal(1, only.GetProperty("members").GetInt32());
        using var scope = _app.Services.CreateScope();
        Assert.DoesNotContain(await scope.ServiceProvider.GetRequiredService<LeagueDbContext>().Leagues.ToListAsync(), l => l.Id == alone);
    }

    [Fact]
    public async Task Deleting_the_account_removes_its_last_one_standing_picks()
    {
        var ann = await Register("ann@test.com", "Ann");
        var ben = await Register("ben@test.com", "Ben");
        var id = await CreateLeague(ann);
        await Join(ben, await JoinCode(ann, id));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LeagueDbContext>();
            foreach (var user in await db.Users.ToListAsync())
                db.LastOneStandingPicks.Add(new LastOneStandingPick { LeagueId = id, UserId = user.Id, Gameweek = 1, Team = "Reds" });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, "/api/me", ben, new { password = Password })).StatusCode);

        using var check = _app.Services.CreateScope();
        var picks = await check.ServiceProvider.GetRequiredService<LeagueDbContext>().LastOneStandingPicks.ToListAsync();
        Assert.Single(picks);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, $"/api/leagues/{id}/last-one-standing", ann)).StatusCode);
    }
}
