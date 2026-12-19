#if SERVICE_IDENTITY_NATIVE_QUALIFICATION && SERVICE_OPERATION_MANDATE_NATIVE_QUALIFICATION
using System.Diagnostics;
using System.Text.Json;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    internal sealed class MandateLoadComparison(int size, bool inherited, ITestOutputHelper output)
    {
        internal int Size => size;
        internal bool Inherited => inherited;
        private string Source => inherited ? "Tenant" : "Exact";
        private const int Samples = 120;

        internal async Task SeedAsync(PostgreSqlConnectionFactory factory, ResolvedDatabaseRoute route,
            Dictionary<string, ResourceScopeReference> targets, List<ServiceOperationMandate> direct,
            List<ServiceMandatePolicy> policies, DateTimeOffset start, CancellationToken ct)
        {
            var first = policies[0];
            await using var db = (NpgsqlConnection)await factory.OpenAsync(route, ct);
            await using var tx = await db.BeginTransactionAsync(ct);
            await using var command = new NpgsqlCommand("""
                INSERT INTO identity_access.resource_scopes
                    (identity_scope_id,tenant_id,application_key,resource_scope_id,scope_model_version,
                     scope_type_key,external_resource_id,display_name,status)
                SELECT @scope,@tenant,@app,r,1,'business',n,n,1 FROM unnest(@resources,@names) AS t(r,n)
                WHERE r<>@first;
                INSERT INTO identity_access.service_policy_assignments
                    (identity_scope_id,application_key,service_principal_id,tenant_id,assignment_id,
                     policy_id,policy_version,model_version,resource_scope_id)
                SELECT @scope,@app,@principal,@tenant,gen_random_uuid(),a.policy_id,1,1,t.r
                FROM identity_access.service_policy_assignments a CROSS JOIN unnest(@resources) AS t(r)
                WHERE a.application_key=@app AND a.resource_scope_id=@first AND a.status=2 AND t.r<>@first;
                UPDATE identity_access.service_policy_assignments SET status=2,row_version=2
                WHERE application_key=@app AND identity_scope_id=@scope AND service_principal_id=@principal AND status=1;
                INSERT INTO identity_access.service_operation_mandate_events
                    (identity_scope_id,application_key,mandate_id,revision,mandate_version,event_kind,service_principal_id,
                     client_registration_id,operation_key,model_version,manifest_sha256,tenant_id,resource_scope_id,
                     scope_type_key,external_resource_id,not_before)
                SELECT @scope,@app,m,1,1,'imported',@principal,@client,o,1,@manifest,@tenant,r,'business',n,@start
                FROM unnest(@ids,@operations,@directTargets,@directNames) AS t(m,o,r,n);
                INSERT INTO identity_access.service_governance_events
                    (event_id,identity_scope_id,application_key,service_principal_id,client_registration_id,tenant_id,
                     model_version,manifest_sha256,stream_kind,operation_key,revision,action,mandate_id,mandate_version,not_before)
                SELECT gen_random_uuid(),@scope,@app,@principal,@client,@tenant,1,@manifest,'parent',o,1,'issue',m,1,@start
                FROM unnest(@parents,@keys) AS t(m,o) WHERE @inherited;
                INSERT INTO identity_access.service_governance_events
                    (event_id,identity_scope_id,application_key,service_principal_id,client_registration_id,tenant_id,
                     model_version,manifest_sha256,stream_kind,resource_scope_id,resource_version,scope_type_key,
                     external_resource_id,revision,action)
                SELECT gen_random_uuid(),@scope,@app,@principal,@client,@tenant,1,@manifest,'membership',r,1,'business',n,1,'enroll'
                FROM unnest(@resources,@names) AS t(r,n) WHERE @inherited;
                """, db, tx) { CommandTimeout = 120 };
            var p = command.Parameters;
            p.AddWithValue("scope", route.Request.IdentityScopeId);
            p.AddWithValue("app", route.Request.Application.Value);
            p.AddWithValue("tenant", first.Tenant.TenantId);
            p.AddWithValue("principal", first.Placement.Principal.ServicePrincipalId);
            p.AddWithValue("client", first.Placement.RegistrationId);
            p.AddWithValue("manifest", first.Operation.ManifestSha256);
            p.AddWithValue("start", start.UtcDateTime);
            p.AddWithValue("first", targets["B"].ResourceScopeId);
            p.AddWithValue("resources", targets.Values.Select(t => t.ResourceScopeId).ToArray());
            p.AddWithValue("names", targets.Keys.ToArray());
            p.AddWithValue("ids", direct.Select(t => t.MandateId).ToArray());
            p.AddWithValue("operations", direct.Select(t => t.Operation.OperationKey).ToArray());
            p.AddWithValue("directTargets", direct.Select(t => t.Target.ResourceScopeId).ToArray());
            p.AddWithValue("directNames", direct.Select(t => t.ExternalResourceId).ToArray());
            p.AddWithValue("parents", policies.Select(t => t.ParentId!.Value).ToArray());
            p.AddWithValue("keys", policies.Select(t => t.Operation.OperationKey).ToArray());
            p.AddWithValue("inherited", inherited);
            await command.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            await using var analyze = new NpgsqlCommand("""
                ANALYZE identity_access.service_operation_mandate_events;
                ANALYZE identity_access.service_governance_events;
                ANALYZE identity_access.resource_scopes;
                ANALYZE identity_access.service_policy_assignments;
                """, db);
            await analyze.ExecuteNonQueryAsync(ct);
            if (size == 1000)
                await PlanAsync(db, first, targets["B"], ct);
        }

        private async Task PlanAsync(NpgsqlConnection db, ServiceMandatePolicy policy, ResourceScopeReference target,
            CancellationToken ct)
        {
            await using var explain = new NpgsqlCommand("EXPLAIN (ANALYZE, FORMAT JSON) " +
                PostgreSqlServiceMandateResolver.Query, db);
            foreach (var value in new object[] { target.Tenant.IdentityScopeId, target.Application.Value,
                policy.Placement.Principal.ServicePrincipalId, policy.Placement.RegistrationId, target.Tenant.TenantId,
                target.ResourceScopeId, "business", "B", policy.Operation.OperationKey, 1, policy.Operation.ManifestSha256 })
                explain.Parameters.Add(new NpgsqlParameter { Value = value });
            using var result = JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(ct))!);
            var seen = new HashSet<string>();
            void Visit(JsonElement node)
            {
                if (node.TryGetProperty("Relation Name", out var relation) &&
                    relation.GetString() is "service_operation_mandate_events" or "service_governance_events" or "resource_scopes")
                {
                    seen.Add(relation.GetString()!);
                    var rows = node.GetProperty("Actual Rows").GetDouble() +
                        (node.TryGetProperty("Rows Removed by Filter", out var removed) ? removed.GetDouble() : 0);
                    output.WriteLine($"GI09G_PLAN {Source} {relation} {node.GetProperty("Node Type")} rowsPerLoop={rows}");
                    Assert.True(rows < size, "Resolver scanned a full business cohort.");
                }
                if (node.TryGetProperty("Plans", out var children))
                    foreach (var child in children.EnumerateArray()) Visit(child);
            }
            Visit(result.RootElement[0].GetProperty("Plan"));
            Assert.Contains("service_operation_mandate_events", seen);
            Assert.Contains("service_governance_events", seen);
            Assert.Contains("resource_scopes", seen);
        }

        internal async Task MeasureAsync(NpgsqlConnection db, string app, string[] names,
            Func<int, string, string, Task> check, CancellationToken ct)
        {
            await using var counts = new NpgsqlCommand("""
                SELECT ARRAY[
                (SELECT count(*) FROM identity_access.service_operation_mandate_events WHERE application_key=@app),
                (SELECT count(*) FROM identity_access.service_governance_events WHERE application_key=@app AND stream_kind='parent'),
                (SELECT count(*) FROM identity_access.service_governance_events WHERE application_key=@app AND stream_kind='membership'),
                (SELECT count(*) FROM identity_access.service_policy_assignments WHERE application_key=@app AND status=2),
                (SELECT count(*) FROM identity_access.resource_scopes WHERE application_key=@app AND status=1)]
                """, db);
            counts.Parameters.AddWithValue("app", app);
            var actual = (long[])(await counts.ExecuteScalarAsync(ct))!;
            Assert.Equal(new long[] { inherited ? 0 : size * 6, inherited ? 6 : 0, inherited ? size : 0, size, size }, actual);
            for (var i = 0; i < 6; i++) await check(i, names[0], Source);
            await using var reset = new NpgsqlCommand("SELECT pg_stat_statements_reset()", db);
            await reset.ExecuteNonQueryAsync(ct);
            var timings = new double[Samples];
            for (var i = 0; i < Samples; i++)
            {
                var name = names[i * (size - 1) / (Samples - 1)];
                var begin = Stopwatch.GetTimestamp();
                await check(i % 6, name, Source);
                timings[i] = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            }
            await using var stats = new NpgsqlCommand("""
                SELECT coalesce(sum(calls),0)::bigint FROM pg_stat_statements
                WHERE dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
                  AND toplevel AND query NOT ILIKE '%pg_stat_statements%'
                """, db);
            var calls = (long)(await stats.ExecuteScalarAsync(ct))!;
            Assert.True(calls >= Samples);
            Array.Sort(timings);
            double Percentile(int rank) => Math.Round(timings[(rank * Samples + 99) / 100 - 1], 3);
            output.WriteLine("GI09G_RESULT " + JsonSerializer.Serialize(new
            {
                businesses = size, source = Source, mandates = actual[0] + actual[1], memberships = actual[2],
                assignments = actual[3], samples = Samples, statements = calls,
                statementsPerDecision = Math.Round((double)calls / Samples, 3),
                p50Ms = Percentile(50), p95Ms = Percentile(95), p99Ms = Percentile(99)
            }));
        }
    }
}
#endif
