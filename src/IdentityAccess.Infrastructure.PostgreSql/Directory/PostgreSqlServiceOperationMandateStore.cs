using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>Fresh, route-bound metadata reads only. No cache, fallback or mutation.</summary>
    internal sealed class PostgreSqlServiceOperationMandateStore(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceOperationMandateStore
    {
        public async Task<ServiceOperationMandateHead?> GetHeadAsync(ResolvedDatabaseRoute route,
            Guid mandateId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(route);
            if (mandateId == Guid.Empty)
                throw new ArgumentException("A mandate identifier is required.", nameof(mandateId));
            if (route.Request.DataSet != IdentityDataSet.IdentityDirectory)
                throw new InvalidOperationException("The mandate store requires the identity directory route.");

            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            return await ReadHeadAsync(connection, null, route, mandateId, cancellationToken).ConfigureAwait(false);
        }

        internal static async Task<ServiceOperationMandateHead?> ReadHeadAsync(NpgsqlConnection connection,
            NpgsqlTransaction? transaction, ResolvedDatabaseRoute route, Guid mandateId, CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand("""
                SELECT identity_scope_id, application_key, mandate_id, revision, mandate_version, event_kind,
                       service_principal_id, client_registration_id, operation_key, model_version, manifest_sha256,
                       tenant_id, resource_scope_id, scope_type_key, external_resource_id, not_before, expires_at, recorded_at
                FROM identity_access.service_operation_mandate_heads
                WHERE identity_scope_id = @scope AND application_key = @application AND mandate_id = @mandate;
                """, connection, transaction);
            command.Parameters.AddWithValue("scope", route.Request.IdentityScopeId);
            command.Parameters.AddWithValue("application", route.Request.Application.Value);
            command.Parameters.AddWithValue("mandate", mandateId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }

            var scope = reader.GetGuid(0);
            var application = new ApplicationKey(reader.GetString(1));
            var observedMandate = reader.GetGuid(2);
            if (scope != route.Request.IdentityScopeId || application != route.Request.Application ||
                observedMandate != mandateId)
                throw new InvalidOperationException("Mandate head route provenance mismatch.");

            var kind = reader.GetString(5) switch
            {
                "imported" => ServiceOperationMandateEventKind.Imported,
                "activated" => ServiceOperationMandateEventKind.Activated,
                "revoked" => ServiceOperationMandateEventKind.Revoked,
                _ => throw new InvalidOperationException("Unknown retained mandate event kind.")
            };

            var result = new ServiceOperationMandateHead(observedMandate, reader.GetInt64(3), reader.GetInt32(4), kind,
                new ServiceClientPlacement(reader.GetGuid(7), new ServicePrincipalReference(scope, reader.GetGuid(6)), application),
                reader.GetString(8), new ApplicationSecurityModelReference(scope, application, reader.GetInt32(9)),
                reader.GetString(10),
                new ResourceScopeReference(new TenantReference(scope, reader.GetGuid(11)), application, reader.GetGuid(12)),
                new ResourceScopeTypeKey(reader.GetString(13)), reader.GetString(14),
                reader.GetFieldValue<DateTimeOffset>(15), reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
                reader.GetFieldValue<DateTimeOffset>(17));
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Ambiguous current mandate head.");
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
    }
}
