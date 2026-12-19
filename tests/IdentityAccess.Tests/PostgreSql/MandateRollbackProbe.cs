#if SERVICE_IDENTITY_NATIVE_QUALIFICATION && SERVICE_OPERATION_MANDATE_NATIVE_QUALIFICATION
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using IdentityAccess.Api.Security;
using IdentityAccess.Domain;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    internal static class MandateRollbackProbe
    {
        // The old host only receives the explicitly reviewed, never-migrated tenant.
        internal static async Task<ServiceOperationMandate[]> InventoryAsync(NpgsqlConnection db,
            TenantReference reviewed, IReadOnlyList<ServiceOperationMandate> inventory, CancellationToken ct)
        {
            var candidates = inventory.Where(m => m.Target.Tenant == reviewed).ToArray();
            if (candidates.Length == 0) throw new InvalidOperationException("Empty legacy inventory.");
            await using var check = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM identity_access.service_governance_events
                    WHERE identity_scope_id=@scope AND tenant_id=@tenant)
                """, db);
            check.Parameters.AddWithValue("scope", reviewed.IdentityScopeId);
            check.Parameters.AddWithValue("tenant", reviewed.TenantId);
            if (await check.ExecuteScalarAsync(ct) is not false)
                throw new InvalidOperationException("Migrated tenant requires reconciliation.");
            return candidates;
        }

        internal static async Task<string> HistoryAsync(NpgsqlConnection db, CancellationToken ct)
        {
            await using var query = new NpgsqlCommand("""
                SELECT encode(sha256(convert_to(jsonb_build_array(
                    (SELECT jsonb_agg(to_jsonb(g) ORDER BY event_id) FROM identity_access.service_governance_events g),
                    (SELECT jsonb_agg(to_jsonb(d) ORDER BY mandate_id,revision) FROM identity_access.service_operation_mandate_events d),
                    (SELECT jsonb_agg(to_jsonb(a) ORDER BY event_id) FROM identity_access.service_mandate_audit_details a),
                    (SELECT jsonb_agg(to_jsonb(e) ORDER BY event_id) FROM identity_access.service_authorization_events e
                     JOIN identity_access.service_mandate_audit_details USING(event_id)),
                    (SELECT jsonb_agg(to_jsonb(m) ORDER BY to_jsonb(m)::text) FROM identity_access.security_mutation_events m
                     WHERE table_name IN ('service_governance_events','service_operation_mandate_events'))
                )::text,'UTF8')), 'hex')
                """, db);
            return (string)(await query.ExecuteScalarAsync(ct))!;
        }

        internal static async Task VerifyAsync(HttpClient http, NpgsqlConnection db, string bearer, Guid tokenId,
            TenantReference migrated, TenantReference legacy, IReadOnlyList<ServiceOperationMandate> inventory,
            Guid parent, Guid policy, Guid resource, CancellationToken ct)
        {
            async Task<HttpResponseMessage> SendAsync(string path)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                return await http.SendAsync(request, ct);
            }
            static string Exact(Guid id) => $"/api/v1/service-identity/mandates/{id:D}/1/check";
            var denied = inventory.Where(t => t.Target.Tenant == migrated).Select(t => t.MandateId).Append(parent).ToArray();
            Assert.Equal(9, denied.Length);
            foreach (var id in denied)
            {
                using var refusal = await SendAsync(Exact(id));
                Assert.Equal(HttpStatusCode.Forbidden, refusal.StatusCode);
                using var error = JsonDocument.Parse(await refusal.Content.ReadAsStringAsync(ct));
                Assert.Single(error.RootElement.EnumerateObject());
                Assert.Equal("mandate_denied", error.RootElement.GetProperty("error").GetString());
            }
            using var offline = await SendAsync($"/api/v2/service-identity/policies/{policy:D}/resources/{resource:D}/check");
            Assert.Equal(HttpStatusCode.NotFound, offline.StatusCode);
            var ids = new HashSet<Guid>();
            foreach (var item in inventory.Where(m => m.Target.Tenant == legacy))
            {
                using var response = await SendAsync(Exact(item.MandateId));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var proof = body.RootElement;
                Assert.Equal("SERVICE_OPERATION_CHECK_V1", proof.GetProperty("kind").GetString());
                Assert.Equal("allowed", proof.GetProperty("decision").GetString());
                Assert.Equal(item.MandateId, proof.GetProperty("mandateId").GetGuid());
                Assert.Equal(item.Operation.OperationKey, proof.GetProperty("operationKey").GetString());
                Assert.Equal(legacy.TenantId, proof.GetProperty("tenantId").GetGuid());
                Assert.Equal(item.Target.ResourceScopeId, proof.GetProperty("resourceScopeId").GetGuid());
                Assert.Equal(tokenId, proof.GetProperty("tokenId").GetGuid());
                Assert.True(ids.Add(proof.GetProperty("auditEventId").GetGuid()));
            }
            Assert.Equal(6, ids.Count);
            await using var audit = new NpgsqlCommand("""
                SELECT count(*)=6 AND bool_and(e.event_id=ANY(@ids) AND e.tenant_id=@tenant AND e.token_id=@token)
                FROM identity_access.service_authorization_events e
                WHERE e.decision=4 AND NOT EXISTS (
                    SELECT 1 FROM identity_access.service_mandate_audit_details d WHERE d.event_id=e.event_id)
                """, db);
            audit.Parameters.AddWithValue("ids", ids.ToArray());
            audit.Parameters.AddWithValue("tenant", legacy.TenantId);
            audit.Parameters.AddWithValue("token", tokenId);
            Assert.True(await audit.ExecuteScalarAsync(ct) is true);
        }
    }
}
#endif
