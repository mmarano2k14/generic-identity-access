using System.Data;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    public sealed class PostgreSqlServiceMandateReviewStore(IIdentityDatabaseConnectionFactory factory)
    {
        public async Task<ServiceMandateReview> ReviewAsync(ResolvedDatabaseRoute route, ServiceMandateChange change,
            IReadOnlyList<ServiceMandateCoordinate> targets, string? expected, ServiceOperationMandateMutationActor? actor,
            CancellationToken token)
        {
            if ((expected is null) != (actor is null) || targets.Count == 0 ||
                route.Request.DataSet != IdentityDataSet.IdentityDirectory ||
                targets.Any(c => route.Request.IdentityScopeId != c.Scope || route.Request.Application.Value != c.Application) ||
                (actor is not null && (actor.Subject.IdentityScopeId != route.Request.IdentityScopeId ||
                    actor.Application != route.Request.Application)))
                throw new ArgumentException("Invalid governance route or approval.");
            await using var db = (NpgsqlConnection)await factory.OpenAsync(route, token).ConfigureAwait(false);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false);
            try
            {
                // Isolated qualification only. Take locks before the transaction snapshot, never during user review.
                await using var mode = new NpgsqlCommand(actor is null ? "SET TRANSACTION READ ONLY" : """
                    LOCK TABLE identity_access.service_governance_events IN SHARE ROW EXCLUSIVE MODE NOWAIT;
                    LOCK TABLE identity_access.service_operation_mandate_events, identity_access.resource_scopes,
                        identity_access.service_client_registrations, identity_access.service_principals,
                        identity_access.tenants, identity_access.application_security_model_registrations IN SHARE MODE NOWAIT
                    """, db, tx);
                await mode.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                var rows = new List<ServiceMandateSnapshot>();
                foreach (var c in targets.OrderBy(c => c.Resource).ThenBy(c => c.Operation, StringComparer.Ordinal))
                {
                    var read = await PostgreSqlServiceMandateResolver.ReadAsync(db, tx, c, token).ConfigureAwait(false);
                    rows.Add(read.Snapshot ?? throw new IdentityConcurrencyException());
                }
                await using var clock = new NpgsqlCommand("SELECT clock_timestamp()", db, tx);
                var now = new DateTimeOffset((DateTime)(await clock.ExecuteScalarAsync(token).ConfigureAwait(false))!);
                var review = ServiceMandateReview.Evaluate(change, rows.ToArray(), now, expected);
                if (actor is null) return review;

                var ids = new List<Guid>();
                foreach (var row in rows.DistinctBy(r => change.Stream == "parent" ? Guid.Empty : r.Coordinate.Resource))
                {
                    var next = ServiceMandateReview.Project(change, row, now);
                    var head = ServiceMandateReview.Head(next, change.Stream)!;
                    var c = row.Coordinate;
                    var id = Guid.NewGuid();
                    var parent = change.Stream == "parent";
                    await using var append = new NpgsqlCommand(Append, db, tx);
                    var args = append.Parameters;
                    args.AddWithValue("id", id);
                    args.AddWithValue("scope", c.Scope);
                    args.AddWithValue("app", c.Application);
                    args.AddWithValue("principal", c.Principal);
                    args.AddWithValue("client", c.Client);
                    args.AddWithValue("tenant", c.Tenant);
                    args.AddWithValue("model", c.Model);
                    args.AddWithValue("manifest", c.Manifest);
                    args.AddWithValue("stream", change.Stream);
                    args.AddWithValue("revision", head.Revision);
                    args.AddWithValue("action", head.Action);
                    void Bind(string name, NpgsqlDbType type, object? value) => args.Add(name, type).Value = value ?? DBNull.Value;
                    Bind("operation", NpgsqlDbType.Text, change.Stream is "parent" or "operation" ? c.Operation : null);
                    Bind("resource", NpgsqlDbType.Uuid, parent ? null : c.Resource);
                    Bind("resourceVersion", NpgsqlDbType.Bigint, parent ? null : row.ResourceVersion);
                    Bind("type", NpgsqlDbType.Text, parent ? null : c.Type);
                    Bind("external", NpgsqlDbType.Text, parent ? null : c.External);
                    Bind("mandate", NpgsqlDbType.Uuid, head.Mandate);
                    Bind("version", NpgsqlDbType.Integer, head.Version);
                    Bind("start", NpgsqlDbType.TimestampTz, head.NotBefore?.UtcDateTime);
                    Bind("endTime", NpgsqlDbType.TimestampTz, head.ExpiresAt?.UtcDateTime);
                    if (await append.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                        throw new IdentityConcurrencyException();
                    ids.Add(id);
                }
                foreach (var row in rows)
                {
                    var read = await PostgreSqlServiceMandateResolver.ReadAsync(db, tx, row.Coordinate, token).ConfigureAwait(false);
                    var projected = ServiceMandateReview.Project(change, row, now);
                    if (read.Snapshot is not { } actual || (actual with { Direct = projected.Direct }) != projected ||
                        !actual.Direct.SequenceEqual(projected.Direct))
                        throw new IdentityConcurrencyException();
                }
                await using var evidence = new NpgsqlCommand(Evidence, db, tx);
                evidence.Parameters.AddWithValue("ids", ids.ToArray());
                evidence.Parameters.AddWithValue("scope", actor.Subject.IdentityScopeId);
                evidence.Parameters.AddWithValue("app", actor.Application.Value);
                evidence.Parameters.AddWithValue("actor", actor.Subject.UserId);
                evidence.Parameters.AddWithValue("session", actor.SessionId);
                evidence.Parameters.AddWithValue("client", actor.ClientId);
                evidence.Parameters.AddWithValue("context", actor.AuthenticationContextKey);
                evidence.Parameters.AddWithValue("correlation", actor.CorrelationId);
                evidence.Parameters.AddWithValue("expiry", actor.ExpiresAt);
                if (await evidence.ExecuteScalarAsync(token).ConfigureAwait(false) is not long count || count != ids.Count)
                    throw new InvalidOperationException("Current human governance audit required.");
                await tx.CommitAsync(token).ConfigureAwait(false);
                return review;
            }
            catch (PostgresException error) when (error.SqlState is "23505" or "23514" or "40001" or "55P03")
            {
                throw new IdentityConcurrencyException();
            }
        }

        internal const string Append = """
            INSERT INTO identity_access.service_governance_events
                (event_id,identity_scope_id,application_key,service_principal_id,client_registration_id,
                 tenant_id,model_version,manifest_sha256,stream_kind,operation_key,resource_scope_id,
                 resource_version,scope_type_key,external_resource_id,revision,action,mandate_id,mandate_version,not_before,expires_at)
            VALUES (@id,@scope,@app,@principal,@client,@tenant,@model,@manifest,@stream,@operation,@resource,
                @resourceVersion,@type,@external,@revision,@action,@mandate,@version,@start,@endTime)
            """;

        internal const string Evidence = """
            SELECT count(DISTINCT record_key->>'event_id') FROM identity_access.security_mutation_events
            WHERE transaction_id=pg_current_xact_id()::text AND table_name='service_governance_events'
              AND operation='INSERT' AND identity_scope_id=@scope AND application_key=@app
              AND (record_key->>'event_id')::uuid=ANY(@ids)
              AND actor_identity_scope_id=@scope AND actor_user_id=@actor AND actor_session_id=@session
              AND actor_client_id=@client AND actor_application_key=@app AND authentication_context_key=@context
              AND correlation_id=@correlation AND clock_timestamp()<@expiry
            """;
    }
}
