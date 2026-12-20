using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;
using PremLeague.Api.MatchDetail;

namespace PremLeague.Api.Push;

/// <summary>One pass over a competition's matches: records what is new and notifies the followers.</summary>
public class PushNotifier(LeagueDbContext db, IPushSender sender, ILineupSource lineups, TimeProvider clock,
    ILogger<PushNotifier> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<PassResult> RunAsync(string competition, IReadOnlyList<PushMatch> matches, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var recorded = (await db.SentNotifications.Where(s => s.Competition == competition).ToListAsync(ct))
            .ToLookup(s => s.MatchId);

        // First run for this competition (a fresh deploy): matches already underway or over are recorded
        // silently, so nobody is told about things that happened before notifications existed.
        if (!recorded[0].Any(r => r.Event == PushEvents.Seeded))
        {
            foreach (var match in matches)
                foreach (var e in MatchEvents.Detect(match, [], now, seeding: true))
                    db.SentNotifications.Add(Record(competition, match.Id, e, now));
            db.SentNotifications.Add(Record(competition, 0, new DetectedEvent(PushEvents.Seeded, "", false), now));
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Recorded the current {Competition} matches without notifying", competition);
            return Summarise(matches, now);
        }

        List<PushSubscription>? subscribers = null;
        var gone = new HashSet<Guid>();
        var awaiting = false;
        foreach (var match in matches)
        {
            // Outside the Premier League a league is only watched while someone wants it, so a match can first
            // be seen part-way through. Note where it stands without telling anyone, and report from there.
            var joinedLate = competition != "PL" && match.IsLive && !recorded[match.Id].Any()
                && now - match.KickoffUtc > MatchEvents.KickoffFreshFor;
            var found = MatchEvents.Detect(match, recorded[match.Id].ToList(), now, seeding: joinedLate)
                .Select(e => joinedLate ? e with { Notify = false } : e).ToList();

            // Only ask about line-ups when someone is waiting to hear: it costs a request
            if (MatchEvents.LineupsDue(match, now) && !recorded[match.Id].Any(r => r.Event == PushEvents.Lineups))
            {
                subscribers ??= await db.PushSubscriptions.AsNoTracking().ToListAsync(ct);
                if (subscribers.Any(s => s.Wants(PushEvents.Lineups) && s.Cares(match)))
                {
                    if (await LineupsOutAsync(match, ct)) found.Add(new DetectedEvent(PushEvents.Lineups, "", true));
                    else awaiting = true;
                }
            }

            foreach (var e in found)
            {
                // Write first, send second: if anything fails after this, the worst case is a missed
                // notification, never a repeated one. The unique index also stops two instances both sending.
                var row = Record(competition, match.Id, e, now);
                db.SentNotifications.Add(row);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException)
                {
                    db.Entry(row).State = EntityState.Detached;
                    continue;
                }

                if (!e.Notify) continue;
                subscribers ??= await db.PushSubscriptions.AsNoTracking().ToListAsync(ct);
                var targets = subscribers.Where(s => !gone.Contains(s.Id) && s.Wants(e.Event)
                    && s.Cares(match)).ToList();
                if (targets.Count == 0) continue;

                var payload = Payload(match, e);
                logger.LogInformation("Sending {Event} for {Competition} match {MatchId} to {Count} subscribers",
                    e.Event, competition, match.Id, targets.Count);
                var outcomes = await Task.WhenAll(targets.Select(async s => (s.Id, await sender.SendAsync(s, payload, ct))));
                foreach (var (id, outcome) in outcomes)
                    if (outcome == PushOutcome.Gone) gone.Add(id);
            }
        }

        if (gone.Count > 0)
        {
            var ids = gone.ToList();
            await db.PushSubscriptions.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(ct);
            logger.LogInformation("Removed {Count} expired push subscriptions", gone.Count);
        }

        // The earliest time another match comes close enough to ask about its line-ups
        var nextLineups = matches.Where(m => m.Status is "TIMED" or "SCHEDULED")
            .Select(m => (DateTime?)(m.KickoffUtc - MatchDetailService.LineupsFrom))
            .Where(due => due > now).Min();
        return Summarise(matches, now) with { AwaitingLineups = awaiting, NextLineupsUtc = nextLineups };
    }

    private async Task<bool> LineupsOutAsync(PushMatch match, CancellationToken ct)
    {
        try
        {
            return await lineups.AreOutAsync(match.Id, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // A missing line-up mustn't hold up goals in other matches
            logger.LogWarning(ex, "Could not check line-ups for match {MatchId}", match.Id);
            return false;
        }
    }

    public static string Payload(PushMatch match, DetectedEvent e)
    {
        var (title, body) = MatchEvents.Describe(match, e);
        // Premier League ids are bare ("123-goal"); other competitions are prefixed so ids can't collide
        var tag = match.Competition == "PL" ? $"{match.Id}-{e.Event}" : $"{match.Competition}-{match.Id}-{e.Event}";
        return JsonSerializer.Serialize(new
        {
            title, body, url = "/", tag, matchId = match.Id, teams = new[] { match.HomeTeam, match.AwayTeam },
            competition = match.Competition,
        }, Json);
    }

    private static SentNotification Record(string competition, int matchId, DetectedEvent e, DateTime now) =>
        new() { Competition = competition, MatchId = matchId, Event = e.Event, Score = e.Score, SentUtc = now };

    private static PassResult Summarise(IReadOnlyList<PushMatch> matches, DateTime now) =>
        new(matches.Any(m => m.IsLive
                || m.Status is "TIMED" or "SCHEDULED" && m.KickoffUtc <= now.AddMinutes(1) && m.KickoffUtc > now.AddHours(-3)),
            matches.Where(m => m.Status is "TIMED" or "SCHEDULED" && m.KickoffUtc > now)
                .Select(m => (DateTime?)m.KickoffUtc).Min());
}

/// <summary>Whether a match is on (or should be) right now, and when the next one starts.</summary>
public record PassResult(bool Active, DateTime? NextKickoffUtc, bool AwaitingLineups = false,
    DateTime? NextLineupsUtc = null);
