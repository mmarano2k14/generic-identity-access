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
        args.Length == 2 && (args[0] is "apply" or "verify") && args[1].Length == 64 &&
        args[1].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')))
        throw new Refusal("Use inspect, apply <reviewed approval SHA-256>, or verify <original 0037 approval SHA-256> on the local Windows installation.");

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
    var approval = Approval(state, route, catalog);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        state.Oid, state.Database, state.Address, state.Port, state.User,
        schemaVersion = state.Ledger.Length, targetVersion = 38, pendingMigration = state.Ledger.Length == 37 ? catalog[^1] : null,
        state.MandateCount, state.MandateSha256, state.LegacyAccessSha256,
        state.ScopedGroups, state.ScopedMemberships,
        otherClientConnections = state.OtherClients,
        identityListenersStopped = ListenersStopped(),
        approvalSha256 = approval
    }, new JsonSerializerOptions { WriteIndented = true }));

    if (args[0] == "verify")
    {
        // Recovery from an interrupted post-commit readback: reconstruct the
        // original approved 0037 state using ONLY the retained prefix and
        // current protected fingerprints. Never apply, restore or repair.
        stage = "read-only original approval verification";
        if (state.Ledger.Length != 38)
            throw new Refusal("0038 is not installed. Read-only verification cannot close the upgrade.");
        var original = Approval(state with { Ledger = state.Ledger.Take(37).ToArray() }, route, catalog);
        var matches = original == args[1];
        var quiet = ListenersStopped() && state.OtherClients == 0;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            originalApprovalMatches = matches,
            reconstructedOriginalApprovalSha256 = original,
            priorReceipts = 37,
            scopedGroups = state.ScopedGroups,
            scopedMemberships = state.ScopedMemberships,
            noConcurrentClients = quiet
        }, new JsonSerializerOptions { WriteIndented = true }));
        if (!matches || !quiet || state.ScopedGroups != 0 || state.ScopedMemberships != 0)
            throw new Refusal("The original approval or quiet/empty scoped-state gate does not match. No changes made.");
        Console.WriteLine("IDENTITY 0038 POST-UPGRADE VERIFICATION - GREEN");
        Console.WriteLine("Original 0037 approval reconstructed exactly; 0038 installed, retained protected rows unchanged, zero scoped groups or assignments. Read only.");
        return 0;
    }

    if (!apply)
    {
        Console.WriteLine("IDENTITY 0038 OPERATIONAL UPGRADE INSPECTION - GREEN");
        Console.WriteLine("Read only; no migration, backup, grant or configuration change.");
        return 0;
    }

    if (args[1] != approval)
        throw new Refusal("Current destination or migration history differs from the reviewed approval.");
    if (state.Ledger.Length == 38)
    {
        Console.WriteLine("IDENTITY 0038 ALREADY INSTALLED - GREEN");
        return 0;
    }
    if (!ListenersStopped() || state.OtherClients != 0)
        throw new Refusal("Stop Identity, workers and other database clients before the reviewed upgrade.");

    stage = "private full database backup";
    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(local))
        throw new Refusal("Private user-local backup directory unavailable.");
    var backupDir = Path.Combine(local, "GenericIdentity", "Backups",
        "schema0037-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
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
        !again.Ledger.SequenceEqual(state.Ledger) || again.MandateCount != state.MandateCount || again.MandateSha256 != state.MandateSha256 ||
        again.LegacyAccessSha256 != state.LegacyAccessSha256 || again.ScopedGroups != state.ScopedGroups ||
        again.ScopedMemberships != state.ScopedMemberships ||
        !CryptographicOperations.FixedTimeEquals(await File.ReadAllBytesAsync(file), configBytes))
        throw new Refusal("Configuration, destination, history or client activity changed after backup. Stop and inspect.");

    stage = "canonical migration";
    await provider.GetRequiredService<IIdentitySchemaMigrator>().MigrateAsync(route, CancellationToken.None);
    // The canonical factory owns a pooled NpgsqlDataSource. Disposing only
    // its borrowed connection leaves an idle backend until provider disposal.
    // Close the tool's own pool before the unchanged zero-client gate.
    await provider.DisposeAsync();
    stage = "post-migration independent readback";
    var after = await InspectAsync(settings, catalog);
    if (after.Oid != state.Oid || after.Database != state.Database || after.Address != state.Address ||
        after.Port != state.Port || after.User != state.User || after.Ledger.Length != 38 ||
        !after.Ledger.Take(37).SequenceEqual(state.Ledger) || after.MandateCount != state.MandateCount || after.MandateSha256 != state.MandateSha256 ||
        after.LegacyAccessSha256 != state.LegacyAccessSha256 || after.ScopedGroups != 0 || after.ScopedMemberships != 0 ||
        after.OtherClients != 0 || !ListenersStopped())
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            sameDestination = after.Oid == state.Oid && after.Database == state.Database && after.Address == state.Address &&
                after.Port == state.Port && after.User == state.User,
            schemaVersion = after.Ledger.Length,
            priorReceiptsUnchanged = after.Ledger.Take(37).SequenceEqual(state.Ledger),
            mandatesUnchanged = after.MandateCount == state.MandateCount && after.MandateSha256 == state.MandateSha256,
            legacyAccessUnchanged = after.LegacyAccessSha256 == state.LegacyAccessSha256,
            after.ScopedGroups, after.ScopedMemberships, after.OtherClients,
            identityListenersStopped = ListenersStopped()
        }, new JsonSerializerOptions { WriteIndented = true }));
        throw new Refusal("Post-migration readback differs; retain backup and inspect without automatic restore.");
    }
    Console.WriteLine("IDENTITY 0038 OPERATIONAL UPGRADE - GREEN");
    Console.WriteLine("37 prior receipts, retained directory, policy, membership, scope, service assignment and mandate/audit records unchanged; canonical 0038 installed; zero scoped groups or assignments created; no grant or config change.");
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

// Keep the exact original approval protocol and serialization field order.
static string Approval(Inspection state, ResolvedDatabaseRoute route, Migration[] catalog) =>
    Digest(JsonSerializer.Serialize(new
    {
        kind = "identity-local-0038-upgrade-v1",
        state.Oid, state.Database, state.Address, state.Port, state.User, state.Ledger, state.MandateSha256, state.LegacyAccessSha256, state.ScopedGroups, state.ScopedMemberships,
        route.DestinationKey, route.ConfigurationRevision, route.RouteVersion,
        catalog
    }));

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
    if (result.Length != 38 || !result.Select(m => m.Version).SequenceEqual(Enumerable.Range(1, 38)) ||
        result[^2].Name != "0037_standing_service_operation_mandates.sql" ||
        result[^1].Name != "0038_scoped_group_memberships.sql")
        throw new Refusal("This explicit upgrade is pinned to canonical migrations 0001–0038.");
    return result;
}

static async Task<Inspection> InspectAsync(NpgsqlConnectionStringBuilder settings, Migration[] catalog)
{
    await using var connection = new NpgsqlConnection(settings.ConnectionString);
    await connection.OpenAsync();
    await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
    await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
        await readOnly.ExecuteNonQueryAsync();
    long oid;
    string db, address, user;
    int port;
    await using (var command = new NpgsqlCommand("""
        SELECT oid::bigint, current_database(), host(inet_server_addr()), inet_server_port(), current_user::text, pg_is_in_recovery()
        FROM pg_database WHERE datname=current_database();
        """, connection, transaction))
    await using (var reader = await command.ExecuteReaderAsync())
    {
        if (!await reader.ReadAsync()) throw new Refusal("Physical database identity unavailable.");
        oid = reader.GetInt64(0);
        db = reader.GetString(1);
        address = reader.GetString(2);
        port = reader.GetInt32(3);
        user = reader.GetString(4);
        if (reader.GetBoolean(5)) throw new Refusal("The configured destination is a standby.");
    }
    if (db != settings.Database || address is not ("127.0.0.1" or "::1") ||
        port != settings.Port || user != settings.Username)
        throw new Refusal("Actual physical database, host, port or user differs from the private local configuration.");

    var history = new List<Receipt>();
    await using (var command = new NpgsqlCommand("""
        SELECT version, name, trim(checksum), applied_at FROM identity_access.schema_migrations ORDER BY version;
        """, connection, transaction))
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
    if (history.Count is not (37 or 38))
        throw new Refusal("Only the existing complete 0037 or 0038 database is accepted.");
    await using var clients = new NpgsqlCommand("""
        SELECT count(*) FROM pg_stat_activity WHERE datname=current_database()
          AND pid<>pg_backend_pid() AND backend_type='client backend';
        """, connection, transaction);
    var other = (long)(await clients.ExecuteScalarAsync() ?? throw new Refusal("Client activity unavailable."));
    await using var retained = new NpgsqlCommand("""
        SELECT (SELECT count(*) FROM identity_access.service_operation_mandate_events),
               jsonb_build_object(
                 'events',(SELECT jsonb_agg(to_jsonb(e) ORDER BY identity_scope_id,application_key,mandate_id,revision)
                           FROM identity_access.service_operation_mandate_events e),
                 'audits',(SELECT jsonb_agg(to_jsonb(m) ORDER BY (to_jsonb(m))::text)
                           FROM identity_access.security_mutation_events m
                           WHERE table_name='service_operation_mandate_events'))::text;
        """, connection, transaction);
    long mandateCount;
    string mandateSha256;
    await using (var readback = await retained.ExecuteReaderAsync())
    {
        if (!await readback.ReadAsync()) throw new Refusal("Retained registry snapshot unavailable.");
        mandateCount = readback.GetInt64(0);
        mandateSha256 = Digest(readback.GetString(1));
    }

    // Compare actual retained rows, not only counts. Ignore only the additive
    // legacy-default mode columns; check their initialized values separately.
    // No credential records or raw snapshots are printed or written to disk.
    var protectedRelations = new (string Table, bool AddedMode)[]
    {
        ("users", false), ("tenants", false), ("tenant_memberships", false),
        ("user_groups", true), ("group_memberships", true),
        ("managed_group_policy_bindings", false), ("managed_policies", false),
        ("managed_policy_versions", false), ("managed_policy_statements", false),
        ("resource_scopes", false), ("service_policy_assignments", false),
        ("identity_scope_administration_groups", false),
        ("identity_scope_administration_group_memberships", false),
        ("identity_scope_administration_policies", false),
        ("identity_scope_administration_policy_statements", false),
        ("identity_scope_administration_group_policy_bindings", false),
        ("security_mutation_events", false), ("service_authorization_events", false)
    };
    var fingerprints = new List<string>();
    foreach (var relation in protectedRelations)
    {
        var row = relation.AddedMode ? "(to_jsonb(r) - 'membership_scope_mode')" : "to_jsonb(r)";
        // Relation names and expressions are fixed above, never operator input.
        await using var snapshot = new NpgsqlCommand(
            $"SELECT COALESCE(jsonb_agg({row} ORDER BY ({row})::text), '[]'::jsonb)::text FROM identity_access.{relation.Table} r;",
            connection, transaction);
        var json = (string?)await snapshot.ExecuteScalarAsync() ?? throw new Refusal("Protected access snapshot unavailable.");
        fingerprints.Add(relation.Table + ":" + Digest(json));
    }
    var legacyAccessSha256 = Digest(string.Join("\n", fingerprints));
    long scopedGroups = 0, scopedMemberships = 0;
    if (history.Count == 38)
    {
        await using var counts = new NpgsqlCommand("""
            SELECT (SELECT count(*) FROM identity_access.user_groups WHERE membership_scope_mode=2),
                   (SELECT count(*) FROM identity_access.scoped_group_memberships),
                   (SELECT count(*) FROM identity_access.group_memberships WHERE membership_scope_mode<>1),
                   (SELECT count(*) FROM identity_access.user_groups WHERE membership_scope_mode NOT IN (1,2));
            """, connection, transaction);
        await using var reader = await counts.ExecuteReaderAsync();
        if (!await reader.ReadAsync() || reader.GetInt64(2) != 0 || reader.GetInt64(3) != 0)
            throw new Refusal("Legacy/scoped membership mode readback is invalid.");
        scopedGroups = reader.GetInt64(0);
        scopedMemberships = reader.GetInt64(1);
    }
    else
    {
        await using var shape = new NpgsqlCommand("""
            SELECT to_regclass('identity_access.scoped_group_memberships') IS NULL
                AND NOT EXISTS (SELECT 1 FROM information_schema.columns
                    WHERE table_schema='identity_access'
                      AND table_name IN ('user_groups','group_memberships')
                      AND column_name='membership_scope_mode');
            """, connection, transaction);
        if (await shape.ExecuteScalarAsync() is not true)
            throw new Refusal("0037 physical schema already contains unexpected 0038 objects.");
    }
    await transaction.CommitAsync();
    return new Inspection(oid, db, address, port, user, history.ToArray(), other,
        mandateCount, mandateSha256, legacyAccessSha256, scopedGroups, scopedMemberships);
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
internal sealed record Inspection(long Oid, string Database, string Address, int Port, string User, Receipt[] Ledger, long OtherClients, long MandateCount, string MandateSha256, string LegacyAccessSha256, long ScopedGroups, long ScopedMemberships);
internal sealed class Refusal(string message) : Exception(message);
