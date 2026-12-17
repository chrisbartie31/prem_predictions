using System.Net;
using System.Text.Json;
using WebPush;

namespace PremLeague.Api.Push;

public enum PushOutcome { Sent, Gone, Failed }

/// <summary>Delivers one encrypted message to one browser. Faked in tests, so none of them touch the network.</summary>
public interface IPushSender
{
    Task<PushOutcome> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken ct);
}

/// <summary>
/// Uses the WebPush NuGet package (web-push-csharp) for VAPID signing and RFC 8291 payload encryption,
/// rather than hand-rolling the crypto.
/// </summary>
public class WebPushSender(HttpClient http, PushOptions options, ILogger<WebPushSender> logger) : IPushSender
{
    private readonly WebPushClient _client = new(http);
    private readonly VapidDetails _vapid = new(options.Subject, options.PublicKey, options.PrivateKey);

    public async Task<PushOutcome> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken ct)
    {
        var target = new WebPush.PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth);
        try
        {
            // Keep it for an hour: a goal that arrives after the match is over isn't worth showing
            var sendOptions = new Dictionary<string, object> { ["vapidDetails"] = _vapid, ["TTL"] = 3600 };
            await _client.SendNotificationAsync(target, payloadJson, sendOptions, ct);
            return PushOutcome.Sent;
        }
        catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return PushOutcome.Gone;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Push to one subscriber failed: {Message}", ex.Message);
            return PushOutcome.Failed;
        }
    }
}
