using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Push;

namespace PremLeague.Api.Data;

public class LeagueDbContext(DbContextOptions<LeagueDbContext> options) : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext
{
    public DbSet<Match> Matches => Set<Match>();
    public DbSet<Prediction> Predictions => Set<Prediction>();
    public DbSet<League> Leagues => Set<League>();
    public DbSet<LeagueMember> LeagueMembers => Set<LeagueMember>();
    public DbSet<LastOneStandingPick> LastOneStandingPicks => Set<LastOneStandingPick>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<SentNotification> SentNotifications => Set<SentNotification>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<UserSettings> UserSettings => Set<UserSettings>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        PushModel.Configure(modelBuilder);

        modelBuilder.Entity<Match>().Property(m => m.Id).ValueGeneratedNever();
        modelBuilder.Entity<Match>().HasIndex(m => m.Gameweek);
        modelBuilder.Entity<AppUser>().Property(u => u.DisplayName).HasMaxLength(30);

        modelBuilder.Entity<League>().Property(l => l.Name).HasMaxLength(40);
        modelBuilder.Entity<League>().HasIndex(l => l.JoinCode).IsUnique();
        modelBuilder.Entity<LeagueMember>().HasKey(m => new { m.LeagueId, m.UserId });

        // One pick per player, per league, per gameweek. Picks outlive a membership, so past rounds don't change.
        modelBuilder.Entity<LastOneStandingPick>().HasKey(p => new { p.LeagueId, p.UserId, p.Gameweek });
        modelBuilder.Entity<LastOneStandingPick>().Property(p => p.Team).HasMaxLength(60);

        // Only a hash of each reset token is kept, so a copy of the table can't be used to reset anyone's password
        modelBuilder.Entity<PasswordResetToken>().HasIndex(t => t.TokenHash).IsUnique();
        modelBuilder.Entity<PasswordResetToken>().HasIndex(t => t.UserId);
        modelBuilder.Entity<PasswordResetToken>().Property(t => t.TokenHash).HasMaxLength(64);

        // One row per account, which goes when the account does
        modelBuilder.Entity<UserSettings>().HasKey(s => s.UserId);
        modelBuilder.Entity<UserSettings>().HasOne<AppUser>().WithOne()
            .HasForeignKey<UserSettings>(s => s.UserId).OnDelete(DeleteBehavior.Cascade);

        // One prediction per player per match
        modelBuilder.Entity<Prediction>().HasKey(p => new { p.UserId, p.MatchId });
    }
}
