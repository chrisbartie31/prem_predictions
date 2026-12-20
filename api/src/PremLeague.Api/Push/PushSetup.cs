using System.Security.Cryptography;
using WebPush;

namespace PremLeague.Api.Push;

public static class PushSetup
{
    /// <summary>
    /// Registers the push services. Without VAPID keys nothing is sent and the endpoints answer 503
    /// <c>push-not-configured</c>.
    /// </summary>
    public static void AddPush(this IServiceCollection services, IConfiguration config)
    {
        var options = PushOptions.From(config);
        services.AddSingleton(options);
        services.AddSingleton<PushRateLimiter>();
        services.AddSingleton<PushWake>();
        services.AddHttpClient<IPushSender, WebPushSender>(c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<PushNotifier>();
        services.AddSingleton<ILineupSource, MatchDetailLineups>();
        services.AddSingleton<IPushCompetition, PremierLeaguePush>();
        if (options.IsConfigured)
            services.AddHostedService<PushSenderService>();
    }

    /// <summary><c>dotnet run --project api/src/PremLeague.Api -- generate-vapid-keys</c></summary>
    public static bool TryRunCommand(string[] args)
    {
        if (args.Length == 0 || args[0] != "generate-vapid-keys") return false;
        var keys = VapidHelper.GenerateVapidKeys();
        Console.WriteLine("Set these on the host (the private key is a secret: never commit it):");
        Console.WriteLine($"Push__PublicKey={keys.PublicKey}");
        Console.WriteLine($"Push__PrivateKey={keys.PrivateKey}");
        Console.WriteLine("Push__Subject=mailto:you@example.com   # or an https:// URL you own");
        return true;
    }
}
