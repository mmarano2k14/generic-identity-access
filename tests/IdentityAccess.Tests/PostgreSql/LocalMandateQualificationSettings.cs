using System.Text.Json;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>
    /// Read the same private repository-root JSON used by the local Identity host.
    /// No environment exports, connection-string logging, credential prompt, or writes
    /// to the configuration file. The explicit mandate qualification build is the opt-in.
    /// </summary>
    internal static class LocalMandateQualificationSettings
    {
        internal static NpgsqlConnectionStringBuilder Load()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                if (!File.Exists(Path.Combine(directory.FullName, "IdentityAccess.sln")) ||
                    !File.Exists(Path.Combine(directory.FullName, "tests", "IdentityAccess.Tests", "IdentityAccess.Tests.csproj")))
                    continue;

                var file = Path.Combine(directory.FullName, "config.json");
                try { return Parse(File.ReadAllText(file)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException("The existing private repository-root config.json must be readable.");
                }
            }
            throw new InvalidOperationException("IdentityAccess repository root not found from the test assembly.");
        }

        internal static NpgsqlConnectionStringBuilder Parse(string json)
        {
            NpgsqlConnectionStringBuilder settings;
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
                var value = document.RootElement.GetProperty("ConnectionStrings")
                    .GetProperty("IdentityAccessDefault").GetString();
                if (string.IsNullOrWhiteSpace(value) || value == "REPLACE_LOCALLY")
                    throw new InvalidOperationException("Missing local connection.");
                settings = new NpgsqlConnectionStringBuilder(value);
            }
            catch (Exception error) when (error is JsonException or KeyNotFoundException
                or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
            {
                // Do not attach the parser exception: its message could contain a secret.
                throw new InvalidOperationException("Private config.json must contain a valid ConnectionStrings.IdentityAccessDefault.");
            }

            if (settings.Host is not ("localhost" or "127.0.0.1" or "::1") ||
                settings.Port is < 1 or > 65535 ||
                settings.Database != "generic_identity_access_default" ||
                string.IsNullOrWhiteSpace(settings.Username) || string.IsNullOrEmpty(settings.Password))
                throw new InvalidOperationException("Expected the existing local Identity PostgreSQL destination with explicit credentials.");

            // Use the same server, port, username, password and transport settings.
            // Never open or migrate the configured operational Identity database.
            settings.Database = "postgres";
            settings.Pooling = false;
            settings.Enlist = false;
            settings.Timeout = 5;
            settings.CommandTimeout = 60;
            settings.PersistSecurityInfo = false;
            settings.IncludeErrorDetail = false;
            return settings;
        }
    }
}
