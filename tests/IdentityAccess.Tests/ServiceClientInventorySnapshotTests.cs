using IdentityAccess.Application.Authentication;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Tests
{
    public sealed class ServiceClientInventorySnapshotTests
    {
        private const string Issuer = "https://identity.example.test";
        private static readonly ServiceClientPlacement First = new(
            Guid.Parse("00000000-0000-4000-8000-000000000091"),
            new ServicePrincipalReference(Guid.Parse("00000000-0000-4000-8000-000000000092"),
                Guid.Parse("00000000-0000-4000-8000-000000000093")), new ApplicationKey("worker-a"));
        private static readonly ServiceClientPlacement Second = new(
            Guid.Parse("00000000-0000-4000-8000-000000000094"),
            new ServicePrincipalReference(Guid.Parse("00000000-0000-4000-8000-000000000095"),
                Guid.Parse("00000000-0000-4000-8000-000000000096")), new ApplicationKey("worker-b"));

        [Fact]
        public void IndependentInstancesAgreeOnCanonicalInventoryRegardlessOfInputOrder()
        {
            var left = ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { First, Second });
            var right = ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { Second, First });
            Assert.Equal(left.Sha256, right.Sha256);
            Assert.Equal(64, left.Sha256.Length);
            Assert.Equal(left.Placements.ToArray(), right.Placements.ToArray());
            var firstRegistry = left.CreatePinnedRegistry(Issuer, 1, left.Sha256, Humans());
            var secondRegistry = right.CreatePinnedRegistry(Issuer, 1, left.Sha256, Humans());
            foreach (var placement in new[] { First, Second })
            {
                Assert.True(firstRegistry.TryGet(placement.ClientId, out var a));
                Assert.True(secondRegistry.TryGet(placement.ClientId, out var b));
                Assert.Equal(placement, a);
                Assert.Equal(a, b);
            }
        }

        [Fact]
        public void SnapshotCopiesInputAndRetainsAllHistoricalReservations()
        {
            var input = new List<ServiceClientPlacement> { First };
            var first = ServiceClientInventorySnapshot.Create(Issuer, 1, input);
            input.Add(Second);
            var next = ServiceClientInventorySnapshot.Create(Issuer, 2, input, first);
            input.Clear();

            Assert.Single(first.Placements);
            Assert.Equal(2, next.Placements.Count);
            Assert.Equal(first.Sha256, next.PredecessorSha256);
            Assert.NotEqual(first.Sha256, next.Sha256);
            var registry = next.CreatePinnedRegistry(Issuer, 2, next.Sha256, Humans());
            Assert.True(registry.TryGet(First.ClientId, out var retained));
            Assert.Equal(First, retained);
        }

        [Theory]
        [InlineData("removed")]
        [InlineData("scope")]
        [InlineData("principal")]
        [InlineData("application")]
        public void PublishedIdentifiersCannotBeRemovedOrReassigned(string variant)
        {
            var first = ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { First });
            var reassigned = new ServiceClientPlacement(First.RegistrationId,
                new ServicePrincipalReference(
                    variant == "scope" ? Guid.NewGuid() : First.Principal.IdentityScopeId,
                    variant == "principal" ? Guid.NewGuid() : First.Principal.ServicePrincipalId),
                variant == "application" ? Second.Application : First.Application);
            var entries = variant == "removed" ? new[] { Second } : new[] { reassigned, Second };
            Assert.Throws<InvalidOperationException>(() =>
                ServiceClientInventorySnapshot.Create(Issuer, 2, entries, first));
        }

        [Theory]
        [InlineData("initial-gap")]
        [InlineData("rollback")]
        [InlineData("skipped")]
        [InlineData("foreign-issuer")]
        public void PublicationMustAdvanceExactlyOneRevisionWithinTheSameIssuer(string variant)
        {
            var first = ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { First });
            var revision = variant switch { "initial-gap" => 2, "rollback" => 1, "skipped" => 3, _ => 2 };
            Assert.Throws<InvalidOperationException>(() => ServiceClientInventorySnapshot.Create(
                variant == "foreign-issuer" ? "https://other.example.test" : Issuer,
                revision, new[] { First }, variant == "initial-gap" ? null : first));
        }

        [Fact]
        public void DuplicateReservationsAreRejectedEvenWhenIdentical()
        {
            Assert.Throws<InvalidOperationException>(() =>
                ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { First, First }));
        }

        [Theory]
        [InlineData("issuer")]
        [InlineData("revision")]
        [InlineData("hash")]
        public void DivergentOrStaleSnapshotCannotActivateAgainstTheTrustedPin(string variant)
        {
            var first = ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { First });
            var next = ServiceClientInventorySnapshot.Create(Issuer, 2, new[] { First, Second }, first);
            Assert.Throws<InvalidOperationException>(() => next.CreatePinnedRegistry(
                variant == "issuer" ? "https://other.example.test" : Issuer,
                variant == "revision" ? 1 : 2,
                variant == "hash" ? first.Sha256 : next.Sha256, Humans()));
        }

        [Fact]
        public void ACompetingPublicationWithSameRevisionCannotUseTheAcceptedContentPin()
        {
            var initial = ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { First });
            var accepted = ServiceClientInventorySnapshot.Create(Issuer, 2, new[] { First, Second }, initial);
            var conflicting = ServiceClientInventorySnapshot.Create(Issuer, 2, new[] { First }, initial);
            Assert.NotEqual(accepted.Sha256, conflicting.Sha256);
            Assert.Throws<InvalidOperationException>(() =>
                conflicting.CreatePinnedRegistry(Issuer, 2, accepted.Sha256, Humans()));
        }

        [Fact]
        public void PinnedSnapshotStillChecksHumanClientCollisions()
        {
            var snapshot = ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { First });
            Assert.Throws<InvalidOperationException>(() =>
                snapshot.CreatePinnedRegistry(Issuer, 1, snapshot.Sha256, Humans(First.ClientId)));
        }

        [Fact]
        public void EmptyInitialInventoryIsValidAndContainsNoAuthority()
        {
            var snapshot = ServiceClientInventorySnapshot.Create(Issuer, 1, Array.Empty<ServiceClientPlacement>());
            var registry = snapshot.CreatePinnedRegistry(Issuer, 1, snapshot.Sha256, Humans());
            Assert.False(registry.TryGet(First.ClientId, out _));
        }

        [Fact]
        public void HashIncludesLogicalPlacementAndIssuer()
        {
            var original = ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { First });
            var remapped = new ServiceClientPlacement(First.RegistrationId, Second.Principal, Second.Application);
            Assert.NotEqual(original.Sha256, ServiceClientInventorySnapshot.Create(Issuer, 1, new[] { remapped }).Sha256);
            Assert.NotEqual(original.Sha256, ServiceClientInventorySnapshot.Create(
                "https://other.example.test", 1, new[] { First }).Sha256);
        }

        private static ConfiguredAuthenticationClientRegistry Humans(string id = "fixture-human") =>
            new(new[]
            {
                new AuthenticationClientRegistration(id, new ApplicationKey("human-app"),
                    "login-context", new[] { "https://fixture.example.test/callback" })
            });
    }
}
