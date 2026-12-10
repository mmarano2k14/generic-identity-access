using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Tests.Authentication
{
    public sealed class ServiceAccessTokenCandidateFactoryTests
    {
        private static ServiceAccessTokenProfile Profile(int lifetime = 300, string audience = "identity-access-service-api") =>
            new(new OidcOptions { Issuer = ServiceAuthenticationTestFixture.Issuer }, audience, lifetime);

        private static async Task<ServiceAuthenticationAdmission> AdmitAsync(ServiceAuthenticationTestFixture f)
        {
            var admission = await f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(),
                TestContext.Current.CancellationToken);
            Assert.NotNull(admission);
            return admission;
        }

        [Fact]
        public void Default_profile_has_distinct_audience_and_short_lifetime()
        {
            var profile = Profile();
            Assert.Equal(ServiceAuthenticationTestFixture.Issuer, profile.Issuer);
            Assert.Equal("identity-access-service-api", profile.Audience);
            Assert.Equal(300, profile.LifetimeSeconds);
        }

        [Theory]
        [InlineData(29)]
        [InlineData(301)]
        public void Out_of_policy_lifetime_is_rejected(int lifetime)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Profile(lifetime));
        }

        [Theory]
        [InlineData("identity-access-api")]
        [InlineData("invalid audience")]
        [InlineData("")]
        public void Invalid_or_human_audience_is_rejected(string audience)
        {
            Assert.ThrowsAny<ArgumentException>(() => Profile(audience: audience));
        }

        [Fact]
        public async Task Candidate_carries_typed_nonhuman_identity_and_admission_provenance()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var admission = await AdmitAsync(f);
            var candidate = ServiceAccessTokenCandidateFactory.Prepare(Profile(), admission,
                f.Principal, f.Client, f.Key, f.Now);
            Assert.NotNull(candidate);
            var record = candidate.Registration;
            Assert.NotEqual(Guid.Empty, record.TokenId);
            Assert.Equal(admission.Placement, record.Placement);
            Assert.Equal(admission.AssertionId, record.AssertionId);
            Assert.Equal(admission.KeyId, record.KeyId);
            Assert.Equal(admission.PublicKeySha256, record.PublicKeySha256);
            Assert.Equal(admission.InventoryRevision, record.InventoryRevision);
            Assert.Equal(admission.InventorySha256, record.InventorySha256);
            Assert.Equal(admission.PrincipalVersion, record.PrincipalVersion);
            Assert.Equal(admission.ClientVersion, record.ClientVersion);
            Assert.Equal(admission.KeyVersion, record.KeyVersion);
            Assert.Equal("identity-access-service-api", record.Audience);
            Assert.Equal(f.Now, record.IssuedAt);
            Assert.Equal(f.Now.AddSeconds(300), record.ExpiresAt);
            Assert.True(record.ExpiresAt > admission.ExpiresAt);
            Assert.Equal(f.Placement.ClientId, candidate.Material.Lookup.ClientId);
            Assert.Equal("ServiceAccessTokenCandidate [not issued]", candidate.ToString());
        }

        [Fact]
        public async Task Lifetime_is_capped_by_current_key_expiry()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var key = f.Key!.Value;
            f.Key = new VersionedRecord<ServiceClientKeyRegistration>(new ServiceClientKeyRegistration(
                key.ClientRegistrationId, key.Principal, key.Application, key.KeyId, key.PublicKeySha256,
                key.NotBefore, f.Now.AddSeconds(90), ServiceClientKeyStatus.Active), f.Key!.Version);
            var admission = await AdmitAsync(f);
            var candidate = ServiceAccessTokenCandidateFactory.Prepare(Profile(), admission,
                f.Principal, f.Client, f.Key, f.Now);
            Assert.NotNull(candidate);
            Assert.Equal(f.Now.AddSeconds(90), candidate.Registration.ExpiresAt);
        }

        [Theory]
        [InlineData("expired-admission")]
        [InlineData("overlong-assertion")]
        [InlineData("assertion-outside-key")]
        [InlineData("clock-regression")]
        [InlineData("issuer")]
        [InlineData("route")]
        [InlineData("inventory-pin")]
        [InlineData("assertion-id")]
        [InlineData("missing-principal")]
        [InlineData("missing-client")]
        [InlineData("missing-key")]
        [InlineData("principal-version")]
        [InlineData("client-version")]
        [InlineData("key-version")]
        [InlineData("key-pin")]
        [InlineData("suspended-principal")]
        [InlineData("suspended-client")]
        [InlineData("revoked-key")]
        public async Task Invalid_or_stale_admission_does_not_prepare_material(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var admission = await AdmitAsync(f);
            var now = f.Now;
            switch (variant)
            {
                case "expired-admission": now = admission.ExpiresAt; break;
                case "overlong-assertion": admission = admission with { ExpiresAt = admission.IssuedAt.AddSeconds(121) }; break;
                case "assertion-outside-key":
                    var currentKey = f.Key!.Value;
                    f.Key = new VersionedRecord<ServiceClientKeyRegistration>(new ServiceClientKeyRegistration(
                        currentKey.ClientRegistrationId, currentKey.Principal, currentKey.Application,
                        currentKey.KeyId, currentKey.PublicKeySha256, currentKey.NotBefore,
                        admission.ExpiresAt.AddSeconds(-1), ServiceClientKeyStatus.Active), f.Key!.Version);
                    break;
                case "clock-regression": now = admission.AdmittedAt.AddTicks(-1); break;
                case "issuer": admission = admission with { Issuer = "https://other.example.test" }; break;
                case "route":
                    admission = admission with { Route = new ResolvedDatabaseRoute(
                        new DatabaseRouteRequest(f.Placement.Application, Guid.NewGuid()), "identity-default",
                        f.Route.ConnectionSecretReference, 1, 1) };
                    break;
                case "inventory-pin": admission = admission with { InventorySha256 = "invalid" }; break;
                case "assertion-id": admission = admission with { AssertionId = Guid.Empty }; break;
                case "missing-principal": f.Principal = null; break;
                case "missing-client": f.Client = null; break;
                case "missing-key": f.Key = null; break;
                case "principal-version":
                    f.Principal = f.Principal! with { Version = f.Principal!.Version + 1 }; break;
                case "client-version":
                    f.Client = f.Client! with { Version = f.Client!.Version + 1 }; break;
                case "key-version":
                    f.Key = f.Key! with { Version = f.Key!.Version + 1 }; break;
                case "key-pin": admission = admission with { PublicKeySha256 = new string('0', 64) }; break;
                case "suspended-principal":
                    f.Principal = new VersionedRecord<ServicePrincipal>(new ServicePrincipal(f.Placement.Principal,
                        f.Placement.Application, "Fixture worker", ServicePrincipalStatus.Suspended), f.Principal!.Version);
                    break;
                case "suspended-client":
                    f.Client = new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                        f.Placement.RegistrationId, f.Placement.Principal, f.Placement.Application,
                        ServiceClientStatus.Suspended), f.Client!.Version);
                    break;
                case "revoked-key":
                    var key = f.Key!.Value;
                    f.Key = new VersionedRecord<ServiceClientKeyRegistration>(new ServiceClientKeyRegistration(
                        key.ClientRegistrationId, key.Principal, key.Application, key.KeyId, key.PublicKeySha256,
                        key.NotBefore, key.ExpiresAt, ServiceClientKeyStatus.Revoked), f.Key!.Version);
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(variant));
            }
            Assert.Null(ServiceAccessTokenCandidateFactory.Prepare(Profile(), admission,
                f.Principal, f.Client, f.Key, now));
        }

        [Fact]
        public async Task Candidate_time_is_rounded_down_to_storage_precision()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var admission = await AdmitAsync(f);
            var now = f.Now.AddTicks(17);
            var candidate = ServiceAccessTokenCandidateFactory.Prepare(Profile(30), admission,
                f.Principal, f.Client, f.Key, now);
            Assert.NotNull(candidate);
            Assert.Equal(f.Now.AddTicks(10), candidate.Registration.IssuedAt);
            Assert.Equal(TimeSpan.FromSeconds(30),
                candidate.Registration.ExpiresAt - candidate.Registration.IssuedAt);
        }

        [Theory]
        [InlineData("expiry")]
        [InlineData("future")]
        [InlineData("audience")]
        [InlineData("placement")]
        [InlineData("stale-version")]
        [InlineData("long-lifetime")]
        [InlineData("invalid-id")]
        public async Task Stored_metadata_eligibility_never_accepts_wrong_current_context(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var admission = await AdmitAsync(f);
            var profile = Profile();
            var candidate = ServiceAccessTokenCandidateFactory.Prepare(profile, admission,
                f.Principal, f.Client, f.Key, f.Now);
            Assert.NotNull(candidate);
            var record = candidate.Registration;
            var now = f.Now;
            var placement = f.Placement;
            Assert.True(ServiceAccessTokenEligibility.IsEligible(profile, record, placement,
                f.Principal, f.Client, f.Key, now));
            switch (variant)
            {
                case "expiry": now = record.ExpiresAt; break;
                case "future": now = record.IssuedAt.AddTicks(-1); break;
                case "audience": record = record with { Audience = "identity-access-api" }; break;
                case "placement": placement = new ServiceClientPlacement(Guid.NewGuid(), f.Placement.Principal,
                    f.Placement.Application); break;
                case "stale-version": record = record with { ClientVersion = record.ClientVersion + 1 }; break;
                case "long-lifetime": record = record with { ExpiresAt = record.ExpiresAt.AddSeconds(1) }; break;
                case "invalid-id": record = record with { TokenId = Guid.Empty }; break;
                default: throw new ArgumentOutOfRangeException(nameof(variant));
            }
            Assert.False(ServiceAccessTokenEligibility.IsEligible(profile, record, placement,
                f.Principal, f.Client, f.Key, now));
        }
    }
}
