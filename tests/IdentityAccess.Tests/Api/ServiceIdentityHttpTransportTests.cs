using System.Net;
using System.Text;
using IdentityAccess.Api.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;

namespace IdentityAccess.Tests.Api
{
    public sealed class ServiceIdentityHttpTransportTests(ApiFactory factory) : IClassFixture<ApiFactory>
    {
        private const string ValidForm =
            "grant_type=client_credentials&client_id=svc-fixture&client_assertion_type=fixture&client_assertion=a.b.c";

        [Fact]
        public void Token_form_contains_only_the_explicit_machine_parameters()
        {
            var values = ServiceTokenHttpEndpoints.ParseForm(ValidForm);
            Assert.Equal(4, values.Count);
            Assert.Equal("a.b.c", values["client_assertion"]);
        }

        [Theory]
        [InlineData("&client_id=another")]
        [InlineData("&scope=admin")]
        [InlineData("&client_secret=fixture")]
        [InlineData("&Client_id=another")]
        [InlineData("&unexpected")]
        public void Token_form_rejects_duplicate_or_unexpected_parameters(string suffix)
        {
            Assert.Throws<ArgumentException>(() => ServiceTokenHttpEndpoints.ParseForm(ValidForm + suffix));
        }

        [Theory]
        [InlineData("{\"displayName\":\"worker\",\"displayName\":\"other\"}")]
        [InlineData("{\"displayName\":\"worker\",\"identityScopeId\":\"foreign\"}")]
        [InlineData("{}")]
        public async Task Administrative_json_requires_exact_declared_fields(string json)
        {
            var http = new DefaultHttpContext();
            http.Request.ContentType = "application/json";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            http.Request.Body = stream;
            await Assert.ThrowsAsync<ArgumentException>(() => ServiceIdentityHttpRequest.ReadJsonAsync(
                http.Request, ["displayName"], [], TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Unknown_content_length_does_not_bypass_body_limit()
        {
            var http = new DefaultHttpContext();
            using var stream = new MemoryStream(new byte[ServiceIdentityHttpRequest.MaximumBodyBytes + 1]);
            http.Request.Body = stream;
            await Assert.ThrowsAsync<ArgumentException>(() =>
                ServiceIdentityHttpRequest.ReadBodyAsync(http.Request, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Disabled_host_does_not_map_service_identity_transport()
        {
            using var http = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost")
            });
            using var session = await http.GetAsync(ServiceTokenHttpEndpoints.SessionPath, TestContext.Current.CancellationToken);
            using var body = new StringContent(ValidForm, Encoding.UTF8, "application/x-www-form-urlencoded");
            using var issuance = await http.PostAsync(ServiceTokenHttpEndpoints.TokenPath, body, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, session.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, issuance.StatusCode);
        }
    }
}
