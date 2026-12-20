using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using PremLeague.Api.Data;

namespace PremLeague.Api.Accounts;

public record ForgotPasswordRequest(string? Email);
public record ResetPasswordRequest(string? Token, string? Password);
public record DeleteAccountRequest(string? Password);

public static class AccountEndpoints
{
    public const string ForgotPasswordReply = "If there's an account for that email, we've sent a link to reset the password.";
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    public static void AddAccountServices(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<AttemptLimiter>();
        services.AddSingleton<BackgroundWork>();
        services.AddScoped<PasswordResetService>();
        services.AddScoped<AccountService>();
        services.AddEmail(config);
    }

    /// <summary>Sign-ups allowed from one address an hour: plenty for friends on one Wi-Fi, too few to flood.</summary>
    public const int SignUpsPerHour = 30;

    /// <summary>Limits how fast one address can create accounts, on the group that maps Identity's endpoints.</summary>
    public static RouteGroupBuilder LimitSignUps(this RouteGroupBuilder auth) =>
        auth.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Request.Path.Value?.EndsWith("/register", StringComparison.OrdinalIgnoreCase) == true
                && !http.RequestServices.GetRequiredService<AttemptLimiter>()
                    .TryAcquire($"register-ip:{Ip(http)}", SignUpsPerHour, Window))
                return TooManyRequests();

            return await next(context);
        });

    public static void MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth");

        // Always 200 with the same body, whether or not the address has an account
        auth.MapPost("/forgot-password", async (ForgotPasswordRequest request, HttpContext http,
            AttemptLimiter limiter, BackgroundWork background) =>
        {
            var email = request.Email?.Trim();
            if (string.IsNullOrEmpty(email) || email.Length > 256)
                return Results.Problem("Enter your email address.", statusCode: 400);

            if (!limiter.TryAcquire($"forgot-ip:{Ip(http)}", 10, Window))
                return TooManyRequests();

            // An address that has used up its allowance gets the usual answer and no email: saying
            // "slow down" would show that the account exists
            if (limiter.TryAcquire($"forgot-email:{email.ToLowerInvariant()}", 3, Window))
                background.Run<PasswordResetService>(service => service.RequestAsync(email));

            return Results.Ok(new { message = ForgotPasswordReply });
        });

        auth.MapPost("/reset-password", async (ResetPasswordRequest request, HttpContext http,
            AttemptLimiter limiter, PasswordResetService service, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrEmpty(request.Password))
                return Results.Problem("A token and a new password are required.", statusCode: 400);

            // Per address, and per link so one leaked address can't be used to guess passwords against it
            if (!limiter.TryAcquire($"reset-ip:{Ip(http)}", 20, Window)
                || !limiter.TryAcquire($"reset-token:{request.Token.Trim()}", 10, Window))
                return TooManyRequests();

            var (result, errors) = await service.ResetAsync(request.Token, request.Password, ct);
            return result switch
            {
                ResetResult.Done => Results.NoContent(),
                // The same shape as the password errors from sign-up
                ResetResult.WeakPassword => Results.ValidationProblem(errors
                    .GroupBy(e => e.Code)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray())),
                _ => Results.Problem("This reset link is invalid or has expired. Ask for a new one.", statusCode: 400),
            };
        });
    }

    /// <summary>DELETE /api/me, with the password in the body so a stolen session can't delete the account.</summary>
    public static void MapDeleteAccount(this RouteGroupBuilder me)
    {
        me.MapDelete("", async ([FromBody] DeleteAccountRequest request, ClaimsPrincipal principal,
            UserManager<AppUser> users, AttemptLimiter limiter, AccountService service, CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            if (!limiter.TryAcquire($"delete-account:{userId}", 5, Window))
                return TooManyRequests();

            return await service.DeleteAsync(userId, request.Password, ct) switch
            {
                DeleteAccountResult.Deleted => Results.NoContent(),
                DeleteAccountResult.NotFound => Results.Unauthorized(),
                // 400, not 401/403: the client treats those as being signed out or not allowed
                _ => Results.Problem("That password isn't right.", statusCode: 400),
            };
        });
    }

    private static string Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static IResult TooManyRequests() =>
        Results.Problem("Too many attempts. Try again in a while.", statusCode: 429);
}
