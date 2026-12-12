using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.ConfigurationRouting;
using IdentityAccess.Infrastructure.PostgreSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

// Explicit local operator maintenance only. Reuse the canonical migrator, never a second DDL path.
// No environment-based configuration, credential prompt, automatic backup restore or auto-retry.
var stage = "arguments";
try
{
    if (!OperatingSystem.IsWindows() || !(args.Length == 1 && args[0] == "inspect" ||
        args.Length == 2 && args[0] == "apply" && args[1].Length == 64 &&
        args[1].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')))
        throw new Refusal("Use inspect or apply <reviewed approval SHA-256> on the local Windows installation.");

    var apply = args[0] == "apply";
    var root = Path.GetFullPath(Directory.GetCurrentDirectory());
    var file = Path.Combine(root, "config.json");
    if (!File.Exists(Path.Combine(root, "IdentityAccess.sln")) || !File.Exists(file) ||
        (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
        throw new Refusal("Run from the existing Identity repository root with its private regular config.json.");

    stage = "private JSON and route";
    var configBytes = await File.ReadAllBytesAsync(file);
    using var stream = new MemoryStream(configBytes, writable: false);
    var config = new ConfigurationBuilder().AddJsonStream(stream).Build();
    var value = config.GetConnectionString("IdentityAccessDefault");
    if (string.IsNullOrWhiteSpace(value) || value == "REPLACE_LOCALLY")
        throw new Refusal("Existing IdentityAccessDefault connection string is required.");

    var settings = new NpgsqlConnectionStringBuilder(value)
    {
        Pooling = false,
        Enlist = false,
        Timeout = 5,
        CommandTimeout = 60,
        PersistSecurityInfo = false,
        IncludeErrorDetail = false
    };
    if (settings.Host is not ("localhost" or "127.0.0.1" or "::1") ||
        settings.Port is < 1 or > 65535 || settings.Database != "generic_identity_access_default" ||
        string.IsNullOrWhiteSpace(settings.Username) || string.IsNullOrEmpty(settings.Password))
        throw new Refusal("Expected the existing local Identity database and explicit configured credentials.");
    // Do not silently translate stronger TLS settings to a weaker backup connection.
    var sslMode = settings.SslMode.ToString().ToLowerInvariant();
    if (sslMode is not ("disable" or "prefer" or "require"))
        throw new Refusal("Backup transport requires separately reviewed settings for this TLS profile.");

    var services = new ServiceCollection();
    services.AddIdentityAccessConfigurationRouting(config.GetSection("IdentityAccess:Routing"),
        Path.Combine(root, "src", "IdentityAccess.Api"));
    services.AddIdentityAccessPostgreSql(config.GetSection("IdentityAccess:PostgreSql"),
        config.GetSection("ConnectionStrings"));
    await using var provider = services.BuildServiceProvider();
    var route = await provider.GetRequiredService<IDatabaseRouteResolver>().ResolveAsync(
        new DatabaseRouteRequest(new ApplicationKey("consumer-app"), Guid.Parse("00000000-0000-0000-0000-000000000001")),
        CancellationToken.None);
    if (route.ConnectionSecretReference != new ConnectionSecretReference("config:IdentityAccessDefault") ||
        route.Provider != "postgresql")
        throw new Refusal("The enrolled consumer-app route does not use the existing default JSON database.");

    stage = "embedded migration catalog";
    var catalog = Catalog();
    stage = "physical destination and migration readback";
    var state = await InspectAsync(settings, catalog);
    var approval = Digest(JsonSerializer.Serialize(new
    {
        kind = "identity-local-0036-upgrade-v1",
        state.Oid, state.Database, state.Address, state.Port, state.User, state.Ledger,
        route.DestinationKey, route.ConfigurationRevision, route.RouteVersion,
        catalog
    }));
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        state.Oid, state.Database, state.Address, state.Port, state.User,
        schemaVersion = state.Ledger.Length, targetVersion = 36, pendingMigration = state.Ledger.Length == 35 ? catalog[^1] : null,
        otherClientConnections = state.OtherClients,
        identityListenersStopped = ListenersStopped(),
        approvalSha256 = approval
    }, new JsonSerializerOptions { WriteIndented = true }));

    if (!apply)
    {
        Console.WriteLine("IDENTITY 0036 OPERATIONAL UPGRADE INSPECTION - GREEN");
        Console.WriteLine("Read only; no migration, backup, grant or configuration change.");
        return 0;
    }

    if (args[1] != approval)
        throw new Refusal("Current destination or migration history differs from the reviewed approval.");
    if (state.Ledger.Length == 36)
    {
        Console.WriteLine("IDENTITY 0036 ALREADY INSTALLED - GREEN");
        return 0;
    }
    if (!ListenersStopped() || state.OtherClients != 0)
        throw new Refusal("Stop Identity, workers and other database clients before the reviewed upgrade.");

    stage = "private full database backup";
    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(local))
        throw new Refusal("Private user-local backup directory unavailable.");
    var backupDir = Path.Combine(local, "GenericIdentity", "Backups",
        "schema0035-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(backupDir);
    var backup = Path.Combine(backupDir, "generic_identity_access_default.dump");
    var passfile = Path.Combine(backupDir, "pgpass.temporary");
    try
    {
        static string Pass(string input)
        {
            if (input.Contains('\r') || input.Contains('\n'))
                throw new Refusal("Unsupported line break in private backup connection data.");
            return input.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(":", "\\:", StringComparison.Ordinal);
        }
        static string Libpq(string input) => "'" + input.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("'", "\\'", StringComparison.Ordinal) + "'";
        var user = settings.Username!;
        await using (var secret = new FileStream(passfile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        await using (var writer = new StreamWriter(secret, new UTF8Encoding(false)))
            await writer.WriteLineAsync(string.Join(":", Pass(settings.Host!), state.Port.ToString(CultureInfo.InvariantCulture),
                Pass(state.Database), Pass(user), Pass(settings.Password!)));
        // The password is not passed on the command line or in a child environment.
        var dsn = "host=" + Libpq(settings.Host!) + " hostaddr=" + Libpq(state.Address) +
            " port=" + state.Port.ToString(CultureInfo.InvariantCulture) + " dbname=" + Libpq(state.Database) +
            " user=" + Libpq(user) + " passfile=" + Libpq(passfile) + " sslmode=" + sslMode + " connect_timeout=5";
        await RunToolAsync("pg_dump", "--no-password", "--dbname=" + dsn, "--format=custom", "--file=" + backup);
    }
    finally
    {
        if (File.Exists(passfile)) File.Delete(passfile);
    }
    if (!File.Exists(backup) || new FileInfo(backup).Length <= 0)
        throw new Refusal("Full backup missing; no migration applied.");
    await RunToolAsync("pg_restore", "--list", backup);
    string backupHash;
    using (var backupStream = File.OpenRead(backup))
        backupHash = Convert.ToHexString(SHA256.HashData(backupStream)).ToLowerInvariant();
    Console.WriteLine("Verified backup archive listing: " + backup);
    Console.WriteLine("Backup SHA-256: " + backupHash);

    stage = "pre-migration recheck";
    var again = await InspectAsync(settings, catalog);
    if (!ListenersStopped() || again.OtherClients != 0 || again.Oid != state.Oid || again.Database != state.Database ||
        again.Address != state.Address || again.Port != state.Port || again.User != state.User ||
        !again.Ledger.SequenceEqual(state.Ledger) ||
        !CryptographicOperations.FixedTimeEquals(await File.ReadAllBytesAsync(file), configBytes))
        throw new Refusal("Configuration, destination, history or client activity changed after backup. Stop and inspect.");

    stage = "canonical migration";
    await provider.GetRequiredService<IIdentitySchemaMigrator>().MigrateAsync(route, CancellationToken.None);
    stage = "post-migration independent readback";
    var after = await InspectAsync(settings, catalog);
    if (after.Oid != state.Oid || after.Database != state.Database || after.Address != state.Address ||
        after.Port != state.Port || after.User != state.User || after.Ledger.Length != 36 ||
        !after.Ledger.Take(35).SequenceEqual(state.Ledger))
        throw new Refusal("Post-migration readback differs; retain backup and inspect without automatic restore.");
    await using (var connection = new NpgsqlConnection(settings.ConnectionString))
    {
        await connection.OpenAsync();
        await using var verify = new NpgsqlCommand("""
            SELECT count(*) FROM identity_access.service_operation_mandate_events;
            """, connection);
        if (await verify.ExecuteScalarAsync() is not long count || count != 0)
            throw new Refusal("Fresh mandate registry is not empty. No automatic cleanup.");
    }
    Console.WriteLine("IDENTITY 0036 OPERATIONAL UPGRADE - GREEN");
    Console.WriteLine("35 prior receipts retained; canonical 0036 installed; empty registry; no grant or config change.");
    return 0;
}
catch (Refusal error)
{
    Console.Error.WriteLine("IDENTITY UPGRADE STOPPED [" + stage + "]: " + error.Message);
    return 1;
}
catch (PostgresException error)
{
    Console.Error.WriteLine("IDENTITY UPGRADE FAILED [" + stage + "]: SQLSTATE " + error.SqlState + ". Inspect before retry; no automatic restore.");
    return 1;
}
catch (Exception)
{
    // Do not expose connection-string values, process command arguments or credential parser exceptions.
    Console.Error.WriteLine("IDENTITY UPGRADE FAILED [" + stage + "]. Inspect local diagnostics and any retained backup before retry.");
    return 1;
}

static string Digest(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

static bool ListenersStopped() =>
    !IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port is 5080 or 7080);

static Migration[] Catalog()
{
    const string marker = ".Migrations.";
    var assembly = typeof(PostgreSqlServiceCollectionExtensions).Assembly;
    var result = assembly.GetManifestResourceNames()
        .Where(name => name.Contains(marker, StringComparison.Ordinal) && name.EndsWith(".sql", StringComparison.Ordinal))
        .Select(name =>
        {
            var file = name[(name.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length)..];
            if (file.Length < 6 || file[4] != '_' || !int.TryParse(file.AsSpan(0, 4), out var version))
                throw new Refusal("Invalid embedded migration filename.");
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)
                ?? throw new Refusal("Missing embedded migration."));
            var sql = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
            return new Migration(version, file, Digest(sql));
        }).OrderBy(m => m.Version).ToArray();
    if (result.Length != 36 || !result.Select(m => m.Version).SequenceEqual(Enumerable.Range(1, 36)) ||
        result[^1].Name != "0036_service_operation_mandates.sql")
        throw new Refusal("This explicit upgrade is pinned to canonical migrations 0001–0036.");
    return result;
}

static async Task<Inspection> InspectAsync(NpgsqlConnectionStringBuilder settings, Migration[] catalog)
{
    await using var connection = new NpgsqlConnection(settings.ConnectionString);
    await connection.OpenAsync();
    long oid;
    string db, address, user;
    int port;
    await using (var command = new NpgsqlCommand("""
        SELECT oid::bigint, current_database(), host(inet_server_addr()), inet_server_port(), current_user::text
        FROM pg_database WHERE datname=current_database();
        """, connection))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        if (!await reader.ReadAsync()) throw new Refusal("Physical database identity unavailable.");
        oid = reader.GetInt64(0);
        db = reader.GetString(1);
        address = reader.GetString(2);
        port = reader.GetInt32(3);
        user = reader.GetString(4);
    }
    if (db != settings.Database || address is not ("127.0.0.1" or "::1") ||
        port != settings.Port || user != settings.Username)
        throw new Refusal("Actual physical database, host, port or user differs from the private local configuration.");

    var history = new List<Receipt>();
    await using (var command = new NpgsqlCommand("""
        SELECT version, name, trim(checksum), applied_at FROM identity_access.schema_migrations ORDER BY version;
        """, connection))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        while (await reader.ReadAsync())
        {
            if (reader.IsDBNull(2)) throw new Refusal("Existing migration checksum is missing; no automatic repair.");
            var row = new Migration(reader.GetInt32(0), reader.GetString(1), reader.GetString(2));
            if (history.Count >= catalog.Length || row != catalog[history.Count])
                throw new Refusal("Existing migration ledger is unknown, gapped or has checksum drift.");
            history.Add(new Receipt(row, reader.GetFieldValue<DateTimeOffset>(3)));
        }
    }
    if (history.Count is not (35 or 36))
        throw new Refusal("Only the existing complete 0035 or 0036 database is accepted.");
    await using var clients = new NpgsqlCommand("""
        SELECT count(*) FROM pg_stat_activity WHERE datname=current_database()
          AND pid<>pg_backend_pid() AND backend_type='client backend';
        """, connection);
    var other = (long)(await clients.ExecuteScalarAsync() ?? throw new Refusal("Client activity unavailable."));
    return new Inspection(oid, db, address, port, user, history.ToArray(), other);
}

static async Task RunToolAsync(string executable, params string[] arguments)
{
    var start = new ProcessStartInfo(executable)
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
    };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    // Sanitize inherited libpq overrides; configuration and authentication are exclusively from the private JSON.
    foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("PG", StringComparison.OrdinalIgnoreCase)).ToArray())
        start.Environment.Remove(key);
    using var process = Process.Start(start) ?? throw new Refusal("Required PostgreSQL client tool failed to start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    await Task.WhenAll(stdout, stderr);
    if (process.ExitCode != 0)
        throw new Refusal(executable + " failed; no automatic retry. Inspect retained private backup files.");
}

internal sealed record Migration(int Version, string Name, string Checksum);
internal sealed record Receipt(Migration Migration, DateTimeOffset AppliedAt);
internal sealed record Inspection(long Oid, string Database, string Address, int Port, string User, Receipt[] Ledger, long OtherClients);
internal sealed class Refusal(string message) : Exception(message);
