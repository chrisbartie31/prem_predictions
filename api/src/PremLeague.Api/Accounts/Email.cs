using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace PremLeague.Api.Accounts;

public record EmailMessage(string To, string Subject, string Text, string Html);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

/// <summary>Sends through Resend (https://resend.com/docs/api-reference/emails/send-email).</summary>
public class ResendEmailSender(HttpClient http, string from) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("emails", new
        {
            from,
            to = new[] { message.To },
            subject = message.Subject,
            html = message.Html,
            text = message.Text,
        }, ct);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>
/// Used when no email provider is set up. Nothing is sent. The message (which holds the reset link) is only
/// logged while developing; elsewhere the logs are readable by more people than the account owner.
/// </summary>
public class LoggingEmailSender(ILogger<LoggingEmailSender> logger, IHostEnvironment environment) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (environment.IsDevelopment())
            logger.LogInformation("Email not configured. Would have sent to {To}: {Subject}\n{Text}",
                message.To, message.Subject, message.Text);
        else
            logger.LogWarning("Email not configured, so an email was not sent. Set Email__ApiKey, Email__From and App__Url.");
        return Task.CompletedTask;
    }
}

public static class EmailSetup
{
    /// <summary>Resend when Email:ApiKey and Email:From are set, otherwise the logging fallback.</summary>
    public static void AddEmail(this IServiceCollection services, IConfiguration config)
    {
        var key = config["Email:ApiKey"];
        var from = config["Email:From"];
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(from))
        {
            services.AddSingleton<IEmailSender, LoggingEmailSender>();
            return;
        }

        services.AddHttpClient<IEmailSender, ResendEmailSender>((client) =>
        {
            client.BaseAddress = new Uri("https://api.resend.com/");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            client.Timeout = TimeSpan.FromSeconds(15);
        }).AddTypedClient<IEmailSender>((client, _) => new ResendEmailSender(client, from));
    }
}
