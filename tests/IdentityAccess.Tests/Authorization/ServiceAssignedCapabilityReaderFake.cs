using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServiceAssignedCapabilityReaderFake(
        Func<IReadOnlyList<AssignedServiceCapabilityGrant>> read) : IServiceAssignedCapabilityReader
    {
        public int Calls { get; private set; }
        public ResolvedDatabaseRoute? Route { get; private set; }
        public ServicePrincipalReference? Principal { get; private set; }
        public TenantReference? Tenant { get; private set; }
        public ApplicationKey? Application { get; private set; }
        public ApplicationSecurityModelReference? Model { get; private set; }
        public ResourceScopeReference? TargetScope { get; private set; }

        public Task<IReadOnlyList<AssignedServiceCapabilityGrant>> ListAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference principal, TenantReference tenant, ApplicationKey application,
            ApplicationSecurityModelReference model, ResourceScopeReference? targetScope,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Route = route;
            Principal = principal;
            Tenant = tenant;
            Application = application;
            Model = model;
            TargetScope = targetScope;
            return Task.FromResult(read());
        }
    }
}
