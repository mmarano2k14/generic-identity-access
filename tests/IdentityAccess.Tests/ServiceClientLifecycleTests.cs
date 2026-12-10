using IdentityAccess.Domain;

namespace IdentityAccess.Tests
{
    public sealed class ServiceClientLifecycleTests
    {
        [Theory]
        [InlineData(ServiceClientStatus.Pending, ServiceClientStatus.Pending, false)]
        [InlineData(ServiceClientStatus.Pending, ServiceClientStatus.Active, true)]
        [InlineData(ServiceClientStatus.Pending, ServiceClientStatus.Suspended, false)]
        [InlineData(ServiceClientStatus.Pending, ServiceClientStatus.Retired, true)]
        [InlineData(ServiceClientStatus.Active, ServiceClientStatus.Pending, false)]
        [InlineData(ServiceClientStatus.Active, ServiceClientStatus.Active, false)]
        [InlineData(ServiceClientStatus.Active, ServiceClientStatus.Suspended, true)]
        [InlineData(ServiceClientStatus.Active, ServiceClientStatus.Retired, true)]
        [InlineData(ServiceClientStatus.Suspended, ServiceClientStatus.Pending, false)]
        [InlineData(ServiceClientStatus.Suspended, ServiceClientStatus.Active, true)]
        [InlineData(ServiceClientStatus.Suspended, ServiceClientStatus.Suspended, false)]
        [InlineData(ServiceClientStatus.Suspended, ServiceClientStatus.Retired, true)]
        [InlineData(ServiceClientStatus.Retired, ServiceClientStatus.Pending, false)]
        [InlineData(ServiceClientStatus.Retired, ServiceClientStatus.Active, false)]
        [InlineData(ServiceClientStatus.Retired, ServiceClientStatus.Suspended, false)]
        [InlineData(ServiceClientStatus.Retired, ServiceClientStatus.Retired, false)]
        public void ClientLifecycleAllowsOnlyExplicitTransitions(ServiceClientStatus current,
            ServiceClientStatus next, bool expected) =>
            Assert.Equal(expected, ServiceClientLifecycle.CanTransition(current, next));

        [Theory]
        [InlineData(ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Pending, false)]
        [InlineData(ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, true)]
        [InlineData(ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Revoked, true)]
        [InlineData(ServiceClientKeyStatus.Active, ServiceClientKeyStatus.Pending, false)]
        [InlineData(ServiceClientKeyStatus.Active, ServiceClientKeyStatus.Active, false)]
        [InlineData(ServiceClientKeyStatus.Active, ServiceClientKeyStatus.Revoked, true)]
        [InlineData(ServiceClientKeyStatus.Revoked, ServiceClientKeyStatus.Pending, false)]
        [InlineData(ServiceClientKeyStatus.Revoked, ServiceClientKeyStatus.Active, false)]
        [InlineData(ServiceClientKeyStatus.Revoked, ServiceClientKeyStatus.Revoked, false)]
        public void KeyLifecycleHasTerminalRevocation(ServiceClientKeyStatus current,
            ServiceClientKeyStatus next, bool expected) =>
            Assert.Equal(expected, ServiceClientLifecycle.CanTransitionKey(current, next));

        [Fact]
        public void UnknownLifecycleStatesAreRefused()
        {
            Assert.False(ServiceClientLifecycle.CanTransition((ServiceClientStatus)0, ServiceClientStatus.Active));
            Assert.False(ServiceClientLifecycle.CanTransition(ServiceClientStatus.Pending, (ServiceClientStatus)99));
            Assert.False(ServiceClientLifecycle.CanTransitionKey((ServiceClientKeyStatus)0, ServiceClientKeyStatus.Active));
            Assert.False(ServiceClientLifecycle.CanTransitionKey(ServiceClientKeyStatus.Pending, (ServiceClientKeyStatus)99));
        }
    }
}
