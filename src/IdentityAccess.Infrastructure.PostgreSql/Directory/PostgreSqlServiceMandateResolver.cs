using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    // Isolated candidate. No DI registration and no V1 fallback on a failed lookup.
    public sealed class PostgreSqlServiceMandateResolver(IIdentityDatabaseConnectionFactory connections)
    {
        public async Task<ServiceMandateResolution> ResolveAsync(ResolvedDatabaseRoute route,
            ServiceMandateCoordinate target, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(route);
            ArgumentNullException.ThrowIfNull(target);
            if (route.Request.DataSet != IdentityDataSet.IdentityDirectory ||
                route.Request.IdentityScopeId != target.Scope || route.Request.Application.Value != target.Application)
                throw new InvalidOperationException("Service mandate route mismatch.");
            await using var connection = (NpgsqlConnection)await connections.OpenAsync(route, token).ConfigureAwait(false);
            return await ReadAsync(connection, null, target, token).ConfigureAwait(false);
        }

        internal static async Task<ServiceMandateResolution> ReadAsync(NpgsqlConnection connection,
            NpgsqlTransaction? transaction, ServiceMandateCoordinate target, CancellationToken token)
        {
            await using var command = new NpgsqlCommand(Query, connection, transaction);
            foreach (var value in new object[] { target.Scope, target.Application, target.Principal, target.Client,
                target.Tenant, target.Resource, target.Type, target.External, target.Operation, target.Model, target.Manifest })
                command.Parameters.Add(new NpgsqlParameter { Value = value });
            var row = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return ServiceMandateResolver.Resolve(target, row is string json ? ServiceMandateResolver.ReadSnapshot(json) : null);
        }

        // Resolve heads before evaluating status, lifetime, manifest or resource version.
        internal const string Query = """
            WITH target AS (
                SELECT r.row_version, statement_timestamp() AS checked_at
                FROM identity_access.resource_scopes r
                JOIN identity_access.tenants t USING(identity_scope_id,tenant_id)
                JOIN identity_access.service_principals p ON p.identity_scope_id=r.identity_scope_id
                    AND p.application_key=r.application_key AND p.service_principal_id=$3::uuid
                JOIN identity_access.service_client_registrations c ON c.service_principal_id=p.service_principal_id
                    AND c.application_key=p.application_key AND c.identity_scope_id=p.identity_scope_id
                    AND c.client_registration_id=$4::uuid
                JOIN identity_access.application_security_model_registrations m ON m.identity_scope_id=r.identity_scope_id
                    AND m.application_key=r.application_key AND m.model_version=r.scope_model_version
                WHERE r.identity_scope_id=$1::uuid AND r.application_key=$2::text AND r.tenant_id=$5::uuid
                    AND r.resource_scope_id=$6::uuid AND r.scope_type_key=$7::text AND r.external_resource_id=$8::text
                    AND m.model_version=$10::integer AND m.manifest_sha256=$11::text
                    AND t.status=1 AND r.status=1 AND p.status=2 AND c.status=2
            ), streams AS (
                SELECT k.kind, jsonb_build_object('Action',g.action,'Revision',g.revision,
                    'Pinned',g.model_version=$10 AND g.manifest_sha256=$11 AND
                        (g.stream_kind='parent' OR (g.scope_type_key=$7 AND g.external_resource_id=$8 AND g.resource_version=t.row_version)),
                    'Mandate',g.mandate_id,'Version',g.mandate_version,
                    'NotBefore',g.not_before,'ExpiresAt',g.expires_at,
                    'Current',coalesce(g.not_before<=t.checked_at AND (g.expires_at IS NULL OR g.expires_at>t.checked_at),false)) AS observation
                FROM target t CROSS JOIN (VALUES ('parent',$9::text,''),('membership','',$6::uuid::text),
                    ('service','',$6::uuid::text),('operation',$9::text,$6::uuid::text)) k(kind,op,resource)
                CROSS JOIN LATERAL (
                    SELECT * FROM identity_access.service_governance_events e
                    WHERE e.identity_scope_id=$1 AND e.application_key=$2 AND e.service_principal_id=$3
                      AND e.client_registration_id=$4 AND e.tenant_id=$5 AND e.stream_kind=k.kind
                      AND coalesce(e.operation_key,'')=k.op AND coalesce(e.resource_scope_id::text,'')=k.resource
                    ORDER BY revision DESC LIMIT 1
                ) g
            ), direct AS (
                SELECT DISTINCT ON (mandate_id) * FROM identity_access.service_operation_mandate_events
                WHERE identity_scope_id=$1 AND application_key=$2 AND service_principal_id=$3
                    AND client_registration_id=$4 AND tenant_id=$5 AND resource_scope_id=$6 AND operation_key=$9
                ORDER BY mandate_id,revision DESC LIMIT 2
            )
            SELECT jsonb_build_object(
                'Coordinate',jsonb_build_object('Scope',$1,'Application',$2,'Principal',$3,'Client',$4,
                    'Tenant',$5,'Resource',$6,'Type',$7,'External',$8,'Operation',$9,'Model',$10,'Manifest',$11),
                'ResourceVersion',t.row_version,
                'Parent',(SELECT observation FROM streams WHERE kind='parent'),
                'Membership',(SELECT observation FROM streams WHERE kind='membership'),
                'Service',(SELECT observation FROM streams WHERE kind='service'),
                'Operation',(SELECT observation FROM streams WHERE kind='operation'),
                'Direct',coalesce((SELECT jsonb_agg(jsonb_build_object('Action',d.event_kind,'Revision',d.revision,
                    'Pinned',d.model_version=$10 AND d.manifest_sha256=$11 AND d.scope_type_key=$7 AND d.external_resource_id=$8,
                    'Mandate',d.mandate_id,'Version',d.mandate_version,
                    'Current',d.not_before<=t.checked_at AND (d.expires_at IS NULL OR d.expires_at>t.checked_at))
                    ORDER BY d.mandate_id) FROM direct d),'[]'::jsonb))::text
            FROM target t
            """;
    }
}
