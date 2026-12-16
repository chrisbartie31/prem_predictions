using Npgsql;
using PremLeague.Api.Data;

namespace PremLeague.Tests;

public class NeonConfigTests
{
    [Fact]
    public void A_neon_address_becomes_an_encrypted_npgsql_connection()
    {
        var result = new NpgsqlConnectionStringBuilder(NeonConfig.ToNpgsql(
            "postgresql://app_owner:p%40ss@ep-example-pooler.example.test/neondb?sslmode=require"));

        Assert.Equal("ep-example-pooler.example.test", result.Host);
        Assert.Equal(5432, result.Port);
        Assert.Equal("neondb", result.Database);
        Assert.Equal("app_owner", result.Username);
        Assert.Equal("p@ss", result.Password);
        Assert.Equal(SslMode.VerifyFull, result.SslMode);
    }
}
