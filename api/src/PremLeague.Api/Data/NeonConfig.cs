using Npgsql;

namespace PremLeague.Api.Data;

public static class NeonConfig
{
    /// <summary>
    /// Reads KEY=value lines (as `neon env pull` writes them) into environment variables,
    /// without replacing any that are already set. For local development only.
    /// </summary>
    public static void LoadEnvFile(string path)
    {
        if (!File.Exists(path))
            return;

        foreach (var line in File.ReadAllLines(path))
        {
            var split = line.IndexOf('=');
            if (split <= 0 || line.StartsWith('#'))
                continue;

            var key = line[..split].Trim();
            if (Environment.GetEnvironmentVariable(key) is null)
                Environment.SetEnvironmentVariable(key, line[(split + 1)..].Trim().Trim('"', '\''));
        }
    }

    /// <summary>The nearest .env.local at or above a folder, if there is one.</summary>
    public static string? FindEnvFile(string from)
    {
        for (var folder = new DirectoryInfo(from); folder is not null; folder = folder.Parent)
        {
            var file = Path.Combine(folder.FullName, ".env.local");
            if (File.Exists(file))
                return file;
        }

        return null;
    }

    /// <summary>Turns Neon's postgresql:// address into the form Npgsql understands.</summary>
    public static string ToNpgsql(string url)
    {
        var uri = new Uri(url);
        var user = uri.UserInfo.Split(':', 2);

        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = uri.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(user[0]),
            Password = user.Length > 1 ? Uri.UnescapeDataString(user[1]) : null,
            // Neon requires TLS; VerifyFull also checks we're talking to the right server
            SslMode = SslMode.VerifyFull,
            ChannelBinding = ChannelBinding.Require,
        }.ConnectionString;
    }
}
