namespace PremLeague.Api.Data;

/// <summary>A password reset link that was emailed. Single use, and only its SHA-256 hash is stored.</summary>
public class PasswordResetToken
{
    public int Id { get; set; }
    public required string UserId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? UsedUtc { get; set; }

    public AppUser? User { get; set; }
}
