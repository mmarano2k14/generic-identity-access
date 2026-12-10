using IdentityAccess.Domain;

namespace IdentityAccess.Tests
{
    public sealed class ServicePrincipalDomainTests
    {
        private static readonly Guid ScopeId = Guid.Parse("00000000-0000-4000-8000-000000000001");
        private static readonly Guid PrincipalId = Guid.Parse("00000000-0000-4000-8000-000000000002");
        private static readonly ApplicationKey Application = new("example-worker");

        [Fact]
        public void ReferenceIncludesIdentityScopeAndStableServiceIdentifier()
        {
            var first = new ServicePrincipalReference(ScopeId, PrincipalId);
            Assert.Equal(first, new ServicePrincipalReference(ScopeId, PrincipalId));
            Assert.NotEqual(first, new ServicePrincipalReference(Guid.NewGuid(), PrincipalId));
            Assert.NotEqual(first, new ServicePrincipalReference(ScopeId, Guid.NewGuid()));
        }

        [Fact]
        public void ReferenceRejectsEmptyIdentifiers()
        {
            Assert.Throws<ArgumentException>(() => new ServicePrincipalReference(Guid.Empty, PrincipalId));
            Assert.Throws<ArgumentException>(() => new ServicePrincipalReference(ScopeId, Guid.Empty));
        }

        [Fact]
        public void ServiceIdentityIsNotAUserSubjectReference()
        {
            object service = new ServicePrincipalReference(ScopeId, PrincipalId);
            object human = new SubjectReference(ScopeId, PrincipalId);
            Assert.NotEqual(human, service);
        }

        [Fact]
        public void RegistrationDefaultsToPendingAndKeepsApplicationBoundary()
        {
            var reference = new ServicePrincipalReference(ScopeId, PrincipalId);
            var registration = new ServicePrincipal(reference, Application, "  Example worker  ");
            Assert.Equal(reference, registration.Reference);
            Assert.Equal(Application, registration.Application);
            Assert.Equal("Example worker", registration.DisplayName);
            Assert.Equal(ServicePrincipalStatus.Pending, registration.Status);
        }

        [Fact]
        public void RegistrationRejectsInvalidMetadata()
        {
            var reference = new ServicePrincipalReference(ScopeId, PrincipalId);
            Assert.Throws<ArgumentNullException>(() => new ServicePrincipal(null!, Application, "Worker"));
            Assert.Throws<ArgumentNullException>(() => new ServicePrincipal(reference, null!, "Worker"));
            Assert.Throws<ArgumentException>(() => new ServicePrincipal(reference, Application, " "));
            Assert.Throws<ArgumentException>(() => new ServicePrincipal(reference, Application, new string('a', 201)));
            Assert.Throws<ArgumentException>(() => new ServicePrincipal(reference, Application, "Worker\ninvalid"));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServicePrincipal(reference, Application, "Worker", (ServicePrincipalStatus)0));
        }

        [Theory]
        [InlineData(ServicePrincipalStatus.Pending)]
        [InlineData(ServicePrincipalStatus.Active)]
        [InlineData(ServicePrincipalStatus.Suspended)]
        [InlineData(ServicePrincipalStatus.Retired)]
        public void RegistrationCanRepresentPersistedLifecycleMetadata(ServicePrincipalStatus status)
        {
            var registration = new ServicePrincipal(new ServicePrincipalReference(ScopeId, PrincipalId), Application, "Worker", status);
            Assert.Equal(status, registration.Status);
        }
    }
}
