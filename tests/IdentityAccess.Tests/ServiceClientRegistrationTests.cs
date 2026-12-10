using IdentityAccess.Domain;

namespace IdentityAccess.Tests
{
    public sealed class ServiceClientRegistrationTests
    {
        private static readonly Guid Scope = Guid.Parse("00000000-0000-4000-8000-000000000051");
        private static readonly Guid PrincipalId = Guid.Parse("00000000-0000-4000-8000-000000000052");
        private static readonly Guid ClientId = Guid.Parse("00000000-0000-4000-8000-000000000053");
        private static readonly Guid KeyId = Guid.Parse("00000000-0000-4000-8000-000000000054");
        private static readonly ApplicationKey Application = new("example-worker");
        private static readonly ServicePrincipalReference Principal = new(Scope, PrincipalId);
        private static readonly DateTimeOffset Start = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        private static readonly string Fingerprint = new('a', 64);

        [Fact]
        public void RegistrationDefaultsToPendingWithDistinctCanonicalClientIdentifier()
        {
            var client = new ServiceClientRegistration(ClientId, Principal, Application);
            var key = new ServiceClientKeyRegistration(ClientId, Principal, Application, KeyId,
                Fingerprint, Start, Start.AddDays(1));

            Assert.Equal(ServiceClientStatus.Pending, client.Status);
            Assert.Equal(ServiceClientKeyStatus.Pending, key.Status);
            Assert.Equal("svc-" + ClientId.ToString("N"), client.ClientId);
            Assert.NotEqual(PrincipalId.ToString("N"), client.ClientId);
            Assert.Equal(Principal, client.Principal);
            Assert.Equal(client.RegistrationId, key.ClientRegistrationId);
            Assert.Equal(Application, key.Application);
            Assert.Equal(Fingerprint, key.PublicKeySha256);
        }

        [Fact]
        public void RegistrationRejectsMissingIdentifiersAndUnknownStates()
        {
            Assert.Throws<ArgumentException>(() => new ServiceClientRegistration(Guid.Empty, Principal, Application));
            Assert.Throws<ArgumentNullException>(() => new ServiceClientRegistration(ClientId, null!, Application));
            Assert.Throws<ArgumentNullException>(() => new ServiceClientRegistration(ClientId, Principal, null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceClientRegistration(ClientId, Principal,
                Application, (ServiceClientStatus)0));
            Assert.Throws<ArgumentException>(() => new ServiceClientKeyRegistration(Guid.Empty, Principal,
                Application, KeyId, Fingerprint, Start, Start.AddDays(1)));
            Assert.Throws<ArgumentException>(() => new ServiceClientKeyRegistration(ClientId, Principal,
                Application, Guid.Empty, Fingerprint, Start, Start.AddDays(1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceClientKeyRegistration(ClientId, Principal,
                Application, KeyId, Fingerprint, Start, Start.AddDays(1), (ServiceClientKeyStatus)0));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not-a-digest")]
        [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
        public void KeyPinRequiresCanonicalSha256(string value)
        {
            Assert.Throws<ArgumentException>(() => new ServiceClientKeyRegistration(ClientId, Principal,
                Application, KeyId, value, Start, Start.AddDays(1)));
        }

        [Fact]
        public void KeyValidityRequiresOrderedTimesAndNormalizesUtc()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceClientKeyRegistration(ClientId,
                Principal, Application, KeyId, Fingerprint, Start, Start));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceClientKeyRegistration(ClientId,
                Principal, Application, KeyId, Fingerprint, Start, Start.AddSeconds(-1)));
            var local = Start.ToOffset(TimeSpan.FromHours(7));
            var key = new ServiceClientKeyRegistration(ClientId, Principal, Application, KeyId,
                Fingerprint, local, local.AddHours(1));
            Assert.Equal(TimeSpan.Zero, key.NotBefore.Offset);
            Assert.Equal(TimeSpan.Zero, key.ExpiresAt.Offset);
            Assert.Equal(Start, key.NotBefore);
        }

        [Theory]
        [InlineData(ServicePrincipalStatus.Pending, ServiceClientStatus.Active, ServiceClientKeyStatus.Active)]
        [InlineData(ServicePrincipalStatus.Suspended, ServiceClientStatus.Active, ServiceClientKeyStatus.Active)]
        [InlineData(ServicePrincipalStatus.Retired, ServiceClientStatus.Active, ServiceClientKeyStatus.Active)]
        [InlineData(ServicePrincipalStatus.Active, ServiceClientStatus.Pending, ServiceClientKeyStatus.Active)]
        [InlineData(ServicePrincipalStatus.Active, ServiceClientStatus.Suspended, ServiceClientKeyStatus.Active)]
        [InlineData(ServicePrincipalStatus.Active, ServiceClientStatus.Retired, ServiceClientKeyStatus.Active)]
        [InlineData(ServicePrincipalStatus.Active, ServiceClientStatus.Active, ServiceClientKeyStatus.Pending)]
        [InlineData(ServicePrincipalStatus.Active, ServiceClientStatus.Active, ServiceClientKeyStatus.Revoked)]
        public void InactiveRegistrationMetadataIsNeverEligible(ServicePrincipalStatus principalStatus,
            ServiceClientStatus clientStatus, ServiceClientKeyStatus keyStatus)
        {
            Assert.False(ServiceClientCredentialEligibility.IsEligible(
                new ServicePrincipal(Principal, Application, "Worker", principalStatus),
                Client(status: clientStatus), Key(status: keyStatus), Start));
        }

        [Theory]
        [InlineData(-1, false)]
        [InlineData(0, true)]
        [InlineData(3599, true)]
        [InlineData(3600, false)]
        [InlineData(3601, false)]
        public void EligibilityUsesInclusiveStartAndExclusiveExpiry(int seconds, bool expected)
        {
            Assert.Equal(expected, ServiceClientCredentialEligibility.IsEligible(
                ActivePrincipal(), Client(), Key(), Start.AddSeconds(seconds)));
        }

        [Theory]
        [InlineData("client-scope")]
        [InlineData("client-principal")]
        [InlineData("client-application")]
        [InlineData("key-scope")]
        [InlineData("key-principal")]
        [InlineData("key-application")]
        [InlineData("key-client")]
        public void EligibilityRequiresEveryRegistrationBoundary(string mismatch)
        {
            var foreignScope = new ServicePrincipalReference(Guid.NewGuid(), PrincipalId);
            var foreignPrincipal = new ServicePrincipalReference(Scope, Guid.NewGuid());
            var foreignApplication = new ApplicationKey("other-worker");
            var client = mismatch switch
            {
                "client-scope" => Client(principal: foreignScope),
                "client-principal" => Client(principal: foreignPrincipal),
                "client-application" => Client(application: foreignApplication),
                _ => Client()
            };
            var key = mismatch switch
            {
                "key-scope" => Key(principal: foreignScope),
                "key-principal" => Key(principal: foreignPrincipal),
                "key-application" => Key(application: foreignApplication),
                "key-client" => Key(clientId: Guid.NewGuid()),
                _ => Key()
            };
            Assert.False(ServiceClientCredentialEligibility.IsEligible(ActivePrincipal(), client, key, Start));
        }

        [Fact]
        public void KeyRotationMayRepresentTwoIndependentEligiblePublicKeysWithoutGrantingAuthority()
        {
            var second = new ServiceClientKeyRegistration(ClientId, Principal, Application, Guid.NewGuid(),
                new string('b', 64), Start, Start.AddHours(1), ServiceClientKeyStatus.Active);
            Assert.NotEqual(KeyId, second.KeyId);
            Assert.True(ServiceClientCredentialEligibility.IsEligible(ActivePrincipal(), Client(), Key(), Start));
            Assert.True(ServiceClientCredentialEligibility.IsEligible(ActivePrincipal(), Client(), second, Start));
            Assert.False(ServiceClientCredentialEligibility.IsEligible(ActivePrincipal(), Client(),
                Key(status: ServiceClientKeyStatus.Revoked), Start));
        }

        private static ServicePrincipal ActivePrincipal() =>
            new(Principal, Application, "Worker", ServicePrincipalStatus.Active);

        private static ServiceClientRegistration Client(ServicePrincipalReference? principal = null,
            ApplicationKey? application = null, ServiceClientStatus status = ServiceClientStatus.Active) =>
            new(ClientId, principal ?? Principal, application ?? Application, status);

        private static ServiceClientKeyRegistration Key(ServicePrincipalReference? principal = null,
            ApplicationKey? application = null, Guid? clientId = null,
            ServiceClientKeyStatus status = ServiceClientKeyStatus.Active) =>
            new(clientId ?? ClientId, principal ?? Principal, application ?? Application, KeyId, Fingerprint,
                Start, Start.AddHours(1), status);
    }
}
