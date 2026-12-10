#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Security.Cryptography;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Native candidate qualification in the already generated local scratch database.</summary>
    internal static class ServiceClientDirectoryNativeScenario
    {
        public static async Task<string> RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute baselineRoute, CancellationToken token)
        {
            var candidate = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "service-identity",
                "service_client_directory.candidate.sql"));
            await using (var connection = await factory.OpenNativeAsync(baselineRoute, token))
            {
                await using var check = new NpgsqlCommand("""
                    SELECT count(*) FROM identity_access.schema_migrations WHERE version = 29;
                    """, connection);
                Assert.Equal(1L, (long)(await check.ExecuteScalarAsync(token)
                    ?? throw new InvalidOperationException("Missing staged migration count.")));
                await using var transaction = await connection.BeginTransactionAsync(token);
                await using var apply = new NpgsqlCommand(candidate, connection, transaction);
                await apply.ExecuteNonQueryAsync(token);
                await transaction.CommitAsync(token);
            }

            var application = new ApplicationKey("credential-worker");
            var scopeA = Guid.NewGuid();
            var scopeB = Guid.NewGuid();
            var routeA = Route(baselineRoute, scopeA, application);
            var routeB = Route(baselineRoute, scopeB, application);
            var routeForeignApp = Route(baselineRoute, scopeA, new ApplicationKey("other-credential-worker"));
            var principalId = Guid.NewGuid();
            var principalA = new ServicePrincipalReference(scopeA, principalId);
            var principalB = new ServicePrincipalReference(scopeB, principalId);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            await principals.CreateAsync(routeA, new ServicePrincipal(principalA, application, "Credential worker A"), token);
            await principals.CreateAsync(routeB, new ServicePrincipal(principalB, application, "Credential worker B"), token);
            var parent = await principals.TransitionAsync(routeA, principalA,
                ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token);

            var validator = new RsaServiceClientPublicKeyValidator();
            var directory = new PostgreSqlServiceClientDirectoryStore(factory, validator);
            var clientA = new ServiceClientPlacement(Guid.NewGuid(), principalA, application);
            var clientB = new ServiceClientPlacement(Guid.NewGuid(), principalB, application);
            Assert.Equal(1L, await directory.CreateClientAsync(routeA, clientA, token));
            Assert.Equal(1L, await directory.CreateClientAsync(routeB, clientB, token));

            var sameIdElsewhere = new ServiceClientPlacement(clientA.RegistrationId, principalB, application);
            Assert.Null(await directory.GetClientAsync(routeB, sameIdElsewhere, token));
            var duplicate = await Assert.ThrowsAsync<PostgresException>(() =>
                directory.CreateClientAsync(routeB, sameIdElsewhere, token));
            Assert.Equal("23505", duplicate.SqlState);

            var wrongParentApplication = new ServiceClientPlacement(Guid.NewGuid(), principalA,
                routeForeignApp.Request.Application);
            var foreignKey = await Assert.ThrowsAsync<PostgresException>(() =>
                directory.CreateClientAsync(routeForeignApp, wrongParentApplication, token));
            Assert.Equal("23503", foreignKey.SqlState);

            var pendingClient = await directory.GetClientAsync(routeA, clientA, token);
            Assert.NotNull(pendingClient);
            Assert.Equal(ServiceClientStatus.Pending, pendingClient.Value.Status);
            Assert.Equal(1L, pendingClient.Version);
            // A structurally valid pending registration must not become active under a pending principal.
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => directory.TransitionClientAsync(routeB,
                clientB, ServiceClientStatus.Pending, ServiceClientStatus.Active, 1, token));
            var blockedClient = await directory.GetClientAsync(routeB, clientB, token);
            Assert.NotNull(blockedClient);
            Assert.Equal(ServiceClientStatus.Pending, blockedClient.Value.Status);
            Assert.Equal(1L, blockedClient.Version);

            using var rsaA = RSA.Create(2048);
            using var rsaB = RSA.Create(2048);
            var derA = rsaA.ExportSubjectPublicKeyInfo();
            var derB = rsaB.ExportSubjectPublicKeyInfo();
            var start = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
            var keyA = Registration(clientA, Guid.NewGuid(), validator.ValidateAndGetFingerprint(derA), start);
            var keyB = Registration(clientA, Guid.NewGuid(), validator.ValidateAndGetFingerprint(derB), start);
            Assert.Equal(1L, await directory.CreateKeyAsync(routeA, clientA, keyA, derA, token));
            Assert.Equal(1L, await directory.CreateKeyAsync(routeA, clientA, keyB, derB, token));

            // Pending key material may be staged under a pending client, but cannot activate yet.
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => directory.TransitionKeyAsync(routeA,
                clientA, keyA.KeyId, ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, 1, token));
            Assert.Equal(2L, await directory.TransitionClientAsync(routeA, clientA,
                ServiceClientStatus.Pending, ServiceClientStatus.Active, 1, token));

            // The store independently rechecks principal state inside the activation transaction.
            var suspendedPrincipal = await principals.TransitionAsync(routeA, principalA,
                ServicePrincipalStatus.Active, ServicePrincipalStatus.Suspended, parent.Version, token);
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => directory.TransitionKeyAsync(routeA,
                clientA, keyA.KeyId, ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, 1, token));
            parent = await principals.TransitionAsync(routeA, principalA,
                ServicePrincipalStatus.Suspended, ServicePrincipalStatus.Active, suspendedPrincipal.Version, token);

            Assert.Null(await directory.GetKeyAsync(routeB, sameIdElsewhere, keyA.KeyId, token));
            Assert.Null(await directory.GetKeyAsync(routeA, clientA, Guid.NewGuid(), token));

            var reusedKey = Registration(clientB, Guid.NewGuid(), keyA.PublicKeySha256, start);
            var reused = await Assert.ThrowsAsync<PostgresException>(() =>
                directory.CreateKeyAsync(routeB, clientB, reusedKey, derA, token));
            Assert.Equal("23505", reused.SqlState);

            var read = await directory.GetKeyAsync(routeA, clientA, keyA.KeyId, token);
            Assert.True(read.HasValue);
            var loaded = read.GetValueOrDefault();
            Assert.Equal(derA, loaded.PublicKeyDer);
            Assert.Equal(keyA.PublicKeySha256, loaded.Record.Value.PublicKeySha256);
            Assert.Equal(keyA.NotBefore, loaded.Record.Value.NotBefore);
            Assert.Equal(keyA.ExpiresAt, loaded.Record.Value.ExpiresAt);
            Assert.Equal(ServiceClientKeyStatus.Pending, loaded.Record.Value.Status);
            Assert.Equal(1L, loaded.Record.Version);

            async Task<bool> ActivateKeyAsync()
            {
                try
                {
                    var version = await directory.TransitionKeyAsync(routeA, clientA, keyA.KeyId,
                        ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, 1, token);
                    Assert.Equal(2L, version);
                    return true;
                }
                catch (IdentityConcurrencyException)
                {
                    return false;
                }
            }

            var competing = await Task.WhenAll(ActivateKeyAsync(), ActivateKeyAsync());
            Assert.Single(competing, value => value);
            Assert.Single(competing, value => !value);
            Assert.Equal(2L, await directory.TransitionKeyAsync(routeA, clientA, keyB.KeyId,
                ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, 1, token));

            var activeClient = await directory.GetClientAsync(routeA, clientA, token);
            Assert.NotNull(activeClient);
            var activeKeyA = await directory.GetKeyAsync(routeA, clientA, keyA.KeyId, token);
            var activeKeyB = await directory.GetKeyAsync(routeA, clientA, keyB.KeyId, token);
            Assert.True(activeKeyA.HasValue);
            Assert.True(activeKeyB.HasValue);
            Assert.True(ServiceClientCredentialEligibility.IsEligible(parent.Value, activeClient.Value,
                activeKeyA.GetValueOrDefault().Record.Value, start));
            Assert.True(ServiceClientCredentialEligibility.IsEligible(parent.Value, activeClient.Value,
                activeKeyB.GetValueOrDefault().Record.Value, start));

            Assert.Equal(3L, await directory.TransitionKeyAsync(routeA, clientA, keyA.KeyId,
                ServiceClientKeyStatus.Active, ServiceClientKeyStatus.Revoked, 2, token));
            var revoked = await directory.GetKeyAsync(routeA, clientA, keyA.KeyId, token);
            Assert.True(revoked.HasValue);
            Assert.False(ServiceClientCredentialEligibility.IsEligible(parent.Value, activeClient.Value,
                revoked.GetValueOrDefault().Record.Value, start));
            await Assert.ThrowsAsync<InvalidOperationException>(() => directory.TransitionKeyAsync(routeA, clientA,
                keyA.KeyId, ServiceClientKeyStatus.Revoked, ServiceClientKeyStatus.Active, 3, token));

            Assert.Equal(3L, await directory.TransitionClientAsync(routeA, clientA,
                ServiceClientStatus.Active, ServiceClientStatus.Suspended, 2, token));
            var suspended = await directory.GetClientAsync(routeA, clientA, token);
            Assert.NotNull(suspended);
            Assert.False(ServiceClientCredentialEligibility.IsEligible(parent.Value, suspended.Value,
                activeKeyB.GetValueOrDefault().Record.Value, start));
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => directory.TransitionClientAsync(routeA,
                clientA, ServiceClientStatus.Active, ServiceClientStatus.Retired, 2, token));
            Assert.Equal(4L, await directory.TransitionClientAsync(routeA, clientA,
                ServiceClientStatus.Suspended, ServiceClientStatus.Active, 3, token));
            Assert.Equal(5L, await directory.TransitionClientAsync(routeA, clientA,
                ServiceClientStatus.Active, ServiceClientStatus.Retired, 4, token));
            var retired = await directory.GetClientAsync(routeA, clientA, token);
            Assert.NotNull(retired);
            Assert.False(ServiceClientCredentialEligibility.IsEligible(parent.Value, retired.Value,
                activeKeyB.GetValueOrDefault().Record.Value, start));

            await using var native = await factory.OpenNativeAsync(routeA, token);
            await RejectAsync(native, clientA, keyA.KeyId, """
                UPDATE identity_access.service_client_keys
                SET status = 2, row_version = row_version + 1
                WHERE client_registration_id = @client AND key_id = @key;
                """, "23514", token);
            await RejectAsync(native, clientA, null, """
                UPDATE identity_access.service_client_registrations
                SET status = 2, row_version = row_version + 1
                WHERE client_registration_id = @client;
                """, "23514", token);
            await RejectAsync(native, clientA, keyA.KeyId, """
                DELETE FROM identity_access.service_client_keys
                WHERE client_registration_id = @client AND key_id = @key;
                """, "55000", token);

            Assert.Equal(5L, await LedgerCountAsync(native, null, clientA, null, token));
            Assert.Equal(1L, await LedgerCountAsync(native, null, clientB, null, token));
            Assert.Equal(3L, await LedgerCountAsync(native, null, clientA, keyA.KeyId, token));
            Assert.Equal(2L, await LedgerCountAsync(native, null, clientA, keyB.KeyId, token));
            var rollback = new ServiceClientPlacement(Guid.NewGuid(), principalA, application);

            await using (var transaction = await native.BeginTransactionAsync(token))
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO identity_access.service_client_registrations
                        (identity_scope_id, application_key, service_principal_id, client_registration_id)
                    VALUES (@scope, @application, @principal, @client);
                    """, native, transaction);
                Bind(insert, rollback);
                await insert.ExecuteNonQueryAsync(token);
                Assert.Equal(1L, await LedgerCountAsync(native, transaction, rollback, null, token));
                await transaction.RollbackAsync(token);
            }
            Assert.Null(await directory.GetClientAsync(routeA, rollback, token));
            Assert.Equal(0L, await LedgerCountAsync(native, null, rollback, null, token));

            await using var total = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE table_name IN ('service_client_registrations', 'service_client_keys');
                """, native);
            Assert.Equal(11L, (long)(await total.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing client audit count.")));
            return MigrationChecksum.Compute(candidate);
        }

        private static ServiceClientKeyRegistration Registration(ServiceClientPlacement placement, Guid keyId,
            string fingerprint, DateTimeOffset start) =>
            new(placement.RegistrationId, placement.Principal, placement.Application, keyId,
                fingerprint, start, start.AddDays(1));

        private static ResolvedDatabaseRoute Route(ResolvedDatabaseRoute baseline, Guid scope, ApplicationKey application) =>
            new(new DatabaseRouteRequest(application, scope), baseline.DestinationKey, baseline.ConnectionSecretReference,
                baseline.ConfigurationRevision, baseline.RouteVersion);

        private static string RepositoryRoot()
        {
            for (DirectoryInfo? current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
                if (File.Exists(Path.Combine(current.FullName, "IdentityAccess.sln")))
                    return current.FullName;
            throw new InvalidOperationException("Repository root could not be located.");
        }

        private static async Task RejectAsync(NpgsqlConnection connection, ServiceClientPlacement placement,
            Guid? keyId, string sql, string expectedState, CancellationToken token)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("client", placement.RegistrationId);
            if (keyId is not null) command.Parameters.AddWithValue("key", keyId.Value);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(token));
            Assert.Equal(expectedState, error.SqlState);
        }

        private static async Task<long> LedgerCountAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
            ServiceClientPlacement placement, Guid? keyId, CancellationToken token)
        {
            var sql = keyId is null ? """
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE table_name = 'service_client_registrations'
                  AND record_key = jsonb_build_object('identity_scope_id', @scope, 'application_key', @application,
                      'service_principal_id', @principal, 'client_registration_id', @client);
                """ : """
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE table_name = 'service_client_keys'
                  AND record_key = jsonb_build_object('identity_scope_id', @scope, 'application_key', @application,
                      'service_principal_id', @principal, 'client_registration_id', @client, 'key_id', @key);
                """;
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            Bind(command, placement);
            if (keyId is not null) command.Parameters.AddWithValue("key", keyId.Value);
            return (long)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing ledger count."));
        }

        private static void Bind(NpgsqlCommand command, ServiceClientPlacement placement)
        {
            command.Parameters.AddWithValue("scope", placement.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", placement.Application.Value);
            command.Parameters.AddWithValue("principal", placement.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("client", placement.RegistrationId);
        }
    }
}
#endif
