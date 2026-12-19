#if SERVICE_IDENTITY_NATIVE_QUALIFICATION && SERVICE_OPERATION_MANDATE_NATIVE_QUALIFICATION
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    internal sealed class ApplicationProbe(HttpClient http, string bearer, Guid policy, Guid resource, Func<Task> checkOwn)
    {
        private string Bearer { get; } = bearer;
        private Guid Policy { get; } = policy;
        private Guid Resource { get; } = resource;

        internal Task CheckOwnAsync() => checkOwn();

        internal static async Task VerifyIsolationAsync(ApplicationProbe left, ApplicationProbe right,
            NpgsqlConnection db, CancellationToken ct)
        {
            Assert.NotEqual(left.Policy, right.Policy);
            Assert.NotEqual(left.Resource, right.Resource);
            Assert.False(string.Equals(left.Bearer, right.Bearer, StringComparison.Ordinal));
            await left.CheckOwnAsync();
            await right.CheckOwnAsync();
            await using var count = new NpgsqlCommand(
                "SELECT count(*) FROM identity_access.service_authorization_events WHERE decision=4", db);
            var before = (long)(await count.ExecuteScalarAsync(ct))!;
            await Task.WhenAll(left.CrossAsync(right, ct), right.CrossAsync(left, ct));
            Assert.Equal(before, (long)(await count.ExecuteScalarAsync(ct))!);
            await left.CheckOwnAsync();
            await right.CheckOwnAsync();
            Assert.Equal(before + 2, (long)(await count.ExecuteScalarAsync(ct))!);
        }

        private async Task CrossAsync(ApplicationProbe other, CancellationToken ct)
        {
            await RefuseAsync(other.Bearer, Policy, Resource, HttpStatusCode.Unauthorized, "invalid_token", ct);
            await RefuseAsync(Bearer, other.Policy, Resource, HttpStatusCode.Forbidden, "mandate_denied", ct);
            await RefuseAsync(Bearer, Policy, other.Resource, HttpStatusCode.Forbidden, "mandate_denied", ct);
        }

        private async Task RefuseAsync(string credential, Guid policyId, Guid resourceId,
            HttpStatusCode expected, string code, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"/api/v2/service-identity/policies/{policyId:D}/resources/{resourceId:D}/check");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            using var response = await http.SendAsync(request, ct);
            Assert.Equal(expected, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            Assert.Single(body.RootElement.EnumerateObject());
            Assert.Equal(code, body.RootElement.GetProperty("error").GetString());
        }
    }
}
#endif
