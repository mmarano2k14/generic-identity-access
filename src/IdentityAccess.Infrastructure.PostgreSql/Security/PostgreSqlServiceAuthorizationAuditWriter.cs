using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using Npgsql;
using NpgsqlTypes;

namespace IdentityAccess.Infrastructure.PostgreSql.Security
{
    /// <summary>Durable service evaluation evidence on the original trusted route.</summary>
    internal sealed class PostgreSqlServiceAuthorizationAuditWriter(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceMandateAuditWriter
    {
        public Task<bool> TryWriteAsync(ResolvedDatabaseRoute route, ServiceAuthorizationAuditEvent auditEvent,
            CancellationToken cancellationToken) => WriteAsync(route, auditEvent, null, cancellationToken);

        public Task<bool> TryWriteMandateAsync(ResolvedDatabaseRoute route, ServiceAuthorizationAuditEvent auditEvent,
            ServiceMandateAuditDetail detail, CancellationToken cancellationToken) =>
            WriteAsync(route, auditEvent, detail ?? throw new ArgumentNullException(nameof(detail)), cancellationToken);

        private async Task<bool> WriteAsync(ResolvedDatabaseRoute route, ServiceAuthorizationAuditEvent auditEvent,
            ServiceMandateAuditDetail? detail, CancellationToken cancellationToken)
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

            if (detail is not null)
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO identity_access.service_mandate_audit_details
                        (event_id, reason, source, mandate_id, mandate_version, resource_version,
                         parent_revision, membership_revision, service_revision, operation_revision, direct_revision)
                    VALUES (@event, @reason, @source, @mandate, @version, @resourceVersion,
                            @parent, @membership, @service, @operation, @direct)
                    """, connection, transaction);
                insert.Parameters.AddWithValue("event", auditEvent.EventId);
                insert.Parameters.AddWithValue("reason", detail.Reason.ToString());
                insert.Parameters.AddWithValue("source", detail.Source.ToString());
                AddNullable(insert, "mandate", NpgsqlDbType.Uuid, detail.MandateId);
                AddNullable(insert, "version", NpgsqlDbType.Integer, detail.Version);
                AddNullable(insert, "resourceVersion", NpgsqlDbType.Bigint, detail.ResourceVersion);
                AddNullable(insert, "parent", NpgsqlDbType.Bigint, detail.ParentRevision);
                AddNullable(insert, "membership", NpgsqlDbType.Bigint, detail.MembershipRevision);
                AddNullable(insert, "service", NpgsqlDbType.Bigint, detail.ServiceRevision);
                AddNullable(insert, "operation", NpgsqlDbType.Bigint, detail.OperationRevision);
                AddNullable(insert, "direct", NpgsqlDbType.Bigint, detail.DirectRevision);
                if (await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1) return false;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        private static void AddNullable(NpgsqlCommand command, string name, NpgsqlDbType type, object? value) =>
            command.Parameters.Add(name, type).Value = value ?? DBNull.Value;
    }
}
