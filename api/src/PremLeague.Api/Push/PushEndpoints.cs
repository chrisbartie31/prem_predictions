using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Push;

public static class PushEndpoints
{
    public static void MapPushEndpoints(this WebApplication app, string corsPolicy)
    {
        var push = app.MapGroup("/api/push").RequireCors(corsPolicy);

        push.MapGet("/key", (PushOptions options) =>
            options.IsConfigured ? Results.Ok(new { publicKey = options.PublicKey }) : NotConfigured());

        push.MapPost("/subscribe", async (SubscribeRequest? request, HttpContext http, PushOptions options,
            PushRateLimiter limiter, LeagueDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (!options.IsConfigured) return NotConfigured();
            if (http.Request.ContentLength > PushLimits.MaxBodyBytes)
                return Results.Json(new { code = "payload-too-large" }, statusCode: StatusCodes.Status413PayloadTooLarge);
            if (request is null) return Invalid("A JSON body is required.");
            if (PushValidation.Check(request, options.AllowAnyHost, out var teams, out var leagues, out var matches) is { } problem) return Invalid(problem);
            if (!limiter.Allow(PushRateLimiter.ClientOf(http)))
                return Results.Json(new { code = "rate-limited", message = "Too many requests. Try again later." },
                    statusCode: StatusCodes.Status429TooManyRequests);

            var now = clock.GetUtcNow().UtcDateTime;
            var subscription = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.Endpoint == request.Endpoint, ct);
            var created = subscription is null;
            if (created)
            {
                if (await db.PushSubscriptions.CountAsync(ct) >= PushLimits.MaxSubscriptions)
                    return Results.Json(new { code = "too-many-subscriptions" }, statusCode: StatusCodes.Status429TooManyRequests);
                subscription = new PushSubscription
                {
                    Id = Guid.NewGuid(), Endpoint = request.Endpoint!, P256dh = request.Keys!.P256dh!,
                    Auth = request.Keys.Auth!, CreatedUtc = now,
                };
                db.PushSubscriptions.Add(subscription);
            }

            subscription!.P256dh = request.Keys!.P256dh!;
            subscription.Auth = request.Keys.Auth!;
            subscription.Teams = string.Join('\n', teams);
            subscription.Leagues = string.Join('\n', leagues);
            subscription.Matches = string.Join('\n', matches);
            subscription.Kickoff = request.Events?.Kickoff ?? true;
            subscription.Goal = request.Events?.Goal ?? true;
            subscription.FullTime = request.Events?.FullTime ?? true;
            subscription.Lineups = request.Events?.Lineups ?? true;
            subscription.UpdatedUtc = now;

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException) when (created)
            {
                // Two requests for the same endpoint at once: the other one won, so say it was updated
                created = false;
            }

            // The sender may be waiting hours for the next kickoff: what was just asked for may be on now
            http.RequestServices.GetService<PushWake>()?.Signal();

            return Results.Ok(new
            {
                created, teams, leagues, matches,
                events = new { kickoff = subscription.Kickoff, goal = subscription.Goal, fullTime = subscription.FullTime, lineups = subscription.Lineups },
            });
        });

        push.MapPost("/unsubscribe", async (UnsubscribeRequest? request, PushOptions options, LeagueDbContext db, CancellationToken ct) =>
        {
            if (!options.IsConfigured) return NotConfigured();
            if (request?.Endpoint is not { Length: > 0 and <= PushLimits.MaxEndpoint } endpoint)
                return Invalid("endpoint is required.");

            var removed = await db.PushSubscriptions.Where(s => s.Endpoint == endpoint).ExecuteDeleteAsync(ct);
            return Results.Ok(new { removed = removed > 0 });
        });
    }

    private static IResult NotConfigured() =>
        Results.Json(new { code = "push-not-configured", message = "Notifications aren't set up on this server." },
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult Invalid(string message) =>
        Results.BadRequest(new { code = "invalid-subscription", message });
}
