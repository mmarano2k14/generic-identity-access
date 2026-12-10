using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using Npgsql;
using NpgsqlTypes;

namespace IdentityAccess.Infrastructure.PostgreSql.Security
{
    /// <summary>Durable service evaluation evidence on the original trusted route.</summary>
    internal sealed class PostgreSqlServiceAuthorizationAuditWriter(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceAuthorizationAuditWriter
    {
        public async Task<bool> TryWriteAsync(ResolvedDatabaseRoute route, ServiceAuthorizationAuditEvent auditEvent,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(route);
            ArgumentNullException.ThrowIfNull(auditEvent);
            var actor = auditEvent.Actor;
            if (route.Request.IdentityScopeId != actor.Principal.IdentityScopeId ||
                route.Request.Application != actor.Application)
                throw new ArgumentException("Service audit actor must match the resolved route.", nameof(auditEvent));

            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                INSERT INTO identity_access.service_authorization_events
                    (event_id, token_id, identity_scope_id, application_key, service_principal_id,
                     client_registration_id, operation_key, model_version, capability_resource,
                     capability_feature, capability_action, tenant_id, resource_scope_id, decision, failure)
                VALUES (@event, @token, @scope, @application, @principal, @client,
                        @operation, @model, @resource, @feature, @action, @tenant, @target, @decision, @failure)
                ON CONFLICT (event_id) DO NOTHING RETURNING 1;
                """, connection, transaction);
            command.Parameters.AddWithValue("event", auditEvent.EventId);
            command.Parameters.AddWithValue("token", auditEvent.TokenId);
            command.Parameters.AddWithValue("scope", actor.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", actor.Application.Value);
            command.Parameters.AddWithValue("principal", actor.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("client", actor.RegistrationId);
            AddNullable(command, "operation", NpgsqlDbType.Varchar, auditEvent.Operation?.Value);
            AddNullable(command, "model", NpgsqlDbType.Integer, auditEvent.Model?.Version);
            AddNullable(command, "resource", NpgsqlDbType.Varchar, auditEvent.Capability?.Resource);
            AddNullable(command, "feature", NpgsqlDbType.Varchar, auditEvent.Capability?.Feature);
            AddNullable(command, "action", NpgsqlDbType.Varchar, auditEvent.Capability?.Action);
            AddNullable(command, "tenant", NpgsqlDbType.Uuid, auditEvent.Tenant?.TenantId);
            AddNullable(command, "target", NpgsqlDbType.Uuid, auditEvent.Resource?.ResourceScopeId);
            command.Parameters.AddWithValue("decision", (short)auditEvent.Decision);
            AddNullable(command, "failure", NpgsqlDbType.Smallint,
                auditEvent.Failure is { } failure ? (short)failure : null);

            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not int)
                return false;

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        private static void AddNullable(NpgsqlCommand command, string name, NpgsqlDbType type, object? value) =>
            command.Parameters.Add(name, type).Value = value ?? DBNull.Value;
    }
}
