using Microsoft.AspNetCore.Identity;

namespace PremLeague.Api.Data;

public class AppUser : IdentityUser
{
    /// <summary>The name other players see. Emails are never shown to them.</summary>
    public string? DisplayName { get; set; }
}
