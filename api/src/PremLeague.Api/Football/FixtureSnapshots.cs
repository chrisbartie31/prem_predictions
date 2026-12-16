using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.EntityFrameworkCore;
using PremLeague.Api.Data;

namespace PremLeague.Api.Football;

/// <summary>
/// Keeps a JSON copy of the fixtures and results in object storage, so they survive
/// losing the database or the football API.
/// </summary>
public class FixtureSnapshots(IAmazonS3 storage, LeagueDbContext db)
{
    // Declared in neon.ts
    public const string Bucket = "uploads";
    public const string Key = "fixtures/latest.json";

    /// <summary>A client for Neon's S3-compatible storage, or null when it isn't configured.</summary>
    public static IAmazonS3? CreateClient(IConfiguration config)
    {
        var endpoint = config["AWS_ENDPOINT_URL_S3"];
        var id = config["AWS_ACCESS_KEY_ID"];
        var secret = config["AWS_SECRET_ACCESS_KEY"];
        if (string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret))
            return null;

        return new AmazonS3Client(new BasicAWSCredentials(id, secret), new AmazonS3Config
        {
            ServiceURL = endpoint,
            AuthenticationRegion = config["AWS_REGION"],
            ForcePathStyle = true, // Neon only supports path-style addresses
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        });
    }

    public async Task<int> SaveAsync(CancellationToken ct)
    {
        var matches = await db.Matches.AsNoTracking().OrderBy(m => m.KickoffUtc).ToListAsync(ct);

        await storage.PutObjectAsync(new PutObjectRequest
        {
            BucketName = Bucket,
            Key = Key,
            ContentBody = JsonSerializer.Serialize(matches, JsonSerializerOptions.Web),
            ContentType = "application/json",
        }, ct);

        return matches.Count;
    }
}
