using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>Append only through the canonical registry's compare-and-set and lifecycle guards.
    /// An exact human mutation ledger row must be visible in the same transaction before commit.</summary>
    internal sealed class PostgreSqlServiceOperationMandateAdministrationStore(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceOperationMandateAdministrationStore
    {
        public Task<ServiceOperationMandateHead> RenewGovernedAsync(ResolvedDatabaseRoute route,
            ServiceOperationMandateHead expected, ReviewedMandateValidity validity,
            ServiceOperationMandateMutationActor actor, CancellationToken cancellationToken) =>
            AppendAsync(route, expected, ServiceOperationMandateEventKind.Activated, null, actor, cancellationToken,
                validity ?? throw new ArgumentNullException(nameof(validity)));

        public Task<ServiceOperationMandateHead> AppendGovernedAsync(ResolvedDatabaseRoute route,
            ServiceOperationMandateHead expected, ServiceOperationMandateEventKind transition,
            int? durationMinutes, ServiceOperationMandateMutationActor actor, CancellationToken cancellationToken) =>
            AppendAsync(route, expected, transition, durationMinutes, actor, cancellationToken, null);

        private async Task<ServiceOperationMandateHead> AppendAsync(ResolvedDatabaseRoute route,
            ServiceOperationMandateHead expected, ServiceOperationMandateEventKind transition,
            int? durationMinutes, ServiceOperationMandateMutationActor actor, CancellationToken cancellationToken, ReviewedMandateValidity? review)
        {
            ArgumentNullException.ThrowIfNull(route);
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(actor);
            PostgreSqlDirectoryGuard.EnsureScope(route, expected.Placement.Principal.IdentityScopeId);
            if (route.Request.Application != expected.Placement.Application ||
                route.Request.IdentityScopeId != actor.Subject.IdentityScopeId ||
                route.Request.Application != actor.Application ||
                route.Request.DataSet != IdentityDataSet.IdentityDirectory)
                throw new InvalidOperationException("Mandate mutation route or actor provenance mismatch.");
            if (!Enum.IsDefined(transition) ||
                (transition == ServiceOperationMandateEventKind.Activated
                    ? review is null && (durationMinutes is null or < 1 or > 1440)
                    : durationMinutes is not null))
                throw new ArgumentException("Invalid explicit mandate transition.");
            if (transition == ServiceOperationMandateEventKind.Imported &&
                (expected.EventKind != ServiceOperationMandateEventKind.Imported || expected.Revision != 1))
                throw new ArgumentException("A reviewed baseline import is required.");
            if (transition != ServiceOperationMandateEventKind.Imported &&
                (expected.EventKind == ServiceOperationMandateEventKind.Revoked || expected.Revision == long.MaxValue))
                throw new IdentityConcurrencyException();
            if (transition == ServiceOperationMandateEventKind.Activated && ((review is null && expected.IsStanding) || expected.Version == int.MaxValue))
                throw new IdentityConcurrencyException();

            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var prior = await PostgreSqlServiceOperationMandateStore.ReadHeadAsync(connection, transaction, route,
                expected.MandateId, cancellationToken).ConfigureAwait(false);
            if (transition == ServiceOperationMandateEventKind.Imported ? prior is not null : prior != expected)
                throw new IdentityConcurrencyException();

            var revision = transition == ServiceOperationMandateEventKind.Imported ? 1 : expected.Revision + 1;
            var version = transition == ServiceOperationMandateEventKind.Activated ? expected.Version + 1 : expected.Version;
            var start = expected.NotBefore;
            var end = expected.ExpiresAt;
            if (transition == ServiceOperationMandateEventKind.Activated)
            {
                start = await DatabaseClockAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                if (review is null)
                {
                    if (expected.ExpiresAt is not { } expiry || start < expiry)
                        throw new IdentityConcurrencyException();
                    end = start.AddMinutes(durationMinutes!.Value);
                }
                else
                {
                    end = review.ExpiresAt;
                    if (start < expected.NotBefore || (end is null && expected.IsStanding) ||
                        (end is { } until && (until.Offset != TimeSpan.Zero || until.Ticks % TimeSpan.TicksPerMinute != 0 ||
                         until <= start || until == expected.ExpiresAt)))
                        throw new ArgumentException("Expected a changed, valid mandate lifetime.");
                }
            }
            var kind = transition switch
            {
                ServiceOperationMandateEventKind.Imported => "imported",
                ServiceOperationMandateEventKind.Activated => "activated",
                ServiceOperationMandateEventKind.Revoked => "revoked",
                _ => throw new ArgumentException("Invalid mandate event kind.")
            };
            try
            {
                // Older schemas still accept the original import, successor and revoke statements.
                const string legacyInsert = """
                    INSERT INTO identity_access.service_operation_mandate_events
                        (identity_scope_id,application_key,mandate_id,revision,mandate_version,event_kind,
                         service_principal_id,client_registration_id,operation_key,model_version,manifest_sha256,
                         tenant_id,resource_scope_id,scope_type_key,external_resource_id,not_before,expires_at)
                    VALUES (@scope,@app,@id,@revision,@version,@kind,@principal,@client,@operation,@model,@manifest,
                        @tenant,@resource,@type,@external,@start,@end);
                    """;
                var statement = review is null ? legacyInsert : legacyInsert
                    .Replace("expires_at)", "expires_at,reviewed_renewal)", StringComparison.Ordinal)
                    .Replace("@end)", "@end,true)", StringComparison.Ordinal);
                await using var insert = new NpgsqlCommand(statement, connection, transaction);
                BindEvent(insert, expected, revision, version, kind);
                insert.Parameters.AddWithValue("operation", expected.OperationKey);
                insert.Parameters.AddWithValue("model", expected.Model.Version);
                insert.Parameters.AddWithValue("manifest", expected.ManifestSha256);
                insert.Parameters.AddWithValue("type", expected.ScopeType.Value);
                insert.Parameters.AddWithValue("external", expected.ExternalResourceId);
                insert.Parameters.AddWithValue("start", start);
                insert.Parameters.AddWithValue("end", NpgsqlTypes.NpgsqlDbType.TimestampTz, (object?)end ?? DBNull.Value);
                if (await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Mandate event append not confirmed.");
            }
            catch (PostgresException error) when (error.SqlState is "23505" or "23514")
            {
                // Only an insert rejection is mapped to conflict. A commit failure is not a conflict.
                throw new IdentityConcurrencyException();
            }

            var recorded = await PostgreSqlServiceOperationMandateStore.ReadHeadAsync(connection, transaction, route,
                expected.MandateId, cancellationToken).ConfigureAwait(false);
            if (recorded is null || recorded != new ServiceOperationMandateHead(expected.MandateId, revision, version,
                transition, expected.Placement, expected.OperationKey, expected.Model, expected.ManifestSha256,
                expected.Target, expected.ScopeType, expected.ExternalResourceId, start, end, recorded.RecordedAt))
                throw new InvalidOperationException("Mandate event readback provenance mismatch.");

            await using (var evidence = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE transaction_id = pg_current_xact_id()::text
                  AND table_name = 'service_operation_mandate_events' AND operation = 'INSERT'
                  AND identity_scope_id = @scope AND application_key = @app
                  AND record_key = jsonb_build_object(
                      'identity_scope_id', @scope, 'application_key', @app, 'mandate_id', @id,
                      'revision', @revision, 'mandate_version', @version, 'event_kind', @kind,
                      'service_principal_id', @principal, 'client_registration_id', @client,
                      'tenant_id', @tenant, 'resource_scope_id', @resource)
                  AND actor_identity_scope_id = @scope AND actor_user_id = @actor_user
                  AND actor_session_id = @actor_session AND actor_client_id = @actor_client
                  AND actor_application_key = @app AND authentication_context_key = @auth_context
                  AND correlation_id = @correlation AND clock_timestamp() < @actor_expiry;
                """, connection, transaction))
            {
                BindEvent(evidence, expected, revision, version, kind);
                evidence.Parameters.AddWithValue("actor_user", actor.Subject.UserId);
                evidence.Parameters.AddWithValue("actor_session", actor.SessionId);
                evidence.Parameters.AddWithValue("actor_client", actor.ClientId);
                evidence.Parameters.AddWithValue("auth_context", actor.AuthenticationContextKey);
                evidence.Parameters.AddWithValue("correlation", actor.CorrelationId);
                evidence.Parameters.AddWithValue("actor_expiry", actor.ExpiresAt);
                if (await evidence.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long count || count != 1)
                    throw new InvalidOperationException("Required current human mandate mutation audit is missing or inconsistent.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return recorded;
        }

        private static async Task<DateTimeOffset> DatabaseClockAsync(NpgsqlConnection connection,
            NpgsqlTransaction transaction, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("SELECT clock_timestamp()", connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (!await reader.ReadAsync(token).ConfigureAwait(false))
                throw new InvalidOperationException("Missing mandate transition database clock.");
            return reader.GetFieldValue<DateTimeOffset>(0);
        }

        private static void BindEvent(NpgsqlCommand command, ServiceOperationMandateHead expected,
            long revision, int version, string kind)
        {
            command.Parameters.AddWithValue("scope", expected.Placement.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("app", expected.Placement.Application.Value);
            command.Parameters.AddWithValue("id", expected.MandateId);
            command.Parameters.AddWithValue("revision", revision);
            command.Parameters.AddWithValue("version", version);
            command.Parameters.AddWithValue("kind", kind);
            command.Parameters.AddWithValue("principal", expected.Placement.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("client", expected.Placement.RegistrationId);
            command.Parameters.AddWithValue("tenant", expected.Target.Tenant.TenantId);
            command.Parameters.AddWithValue("resource", expected.Target.ResourceScopeId);
        }
    }
}
