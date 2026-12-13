using IdentityAccess.Api.Features;
using IdentityAccess.Api.Http;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Microsoft.AspNetCore.Mvc;

namespace IdentityAccess.Api.Controllers
{
    /// <summary>Separate scoped group membership administration. Existing tenant memberships remain independent.</summary>
    [ApiController]
    [Route("api/v1/identity-scopes/{identityScopeId:guid}/tenants/{tenantId:guid}/applications/{applicationKey}")]
    [Produces("application/json")]
    public sealed class ScopedGroupMembershipsController(
        OptionalFeature<IScopedGroupMembershipStore> storeFeature,
        OptionalFeature<IDatabaseRouteResolver> routingFeature,
        OptionalFeature<ITenantGroupAssignmentDelegationGuard> delegationFeature) : ControllerBase
    {
        public sealed record EnableScopedGroupRequest(long ExpectedVersion);
        public sealed record AddScopedMembershipRequest(long ExpectedGroupVersion, long ExpectedScopeVersion, int ExpectedScopeModelVersion);

        [HttpGet("scoped-groups")]
        [RequireAdministrationCapability(IdentityAccessAdministrationCapabilities.Resource, IdentityAccessAdministrationCapabilities.Groups, IdentityAccessAdministrationCapabilities.Read)]
        public async Task<IActionResult> ListGroups(Guid identityScopeId, Guid tenantId, string applicationKey,
            [FromQuery] int offset = 0, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
        {
            if (offset < 0 || limit is < 1 or > 200) return ApiProblems.BadRequest("Invalid page");
            if (!storeFeature.TryGet(out var store) || !routingFeature.TryGet(out var routing))
                return ApiProblems.DirectoryAdministrationUnavailable();
            var app = new ApplicationKey(applicationKey);
            var tenant = new TenantReference(identityScopeId, tenantId);
            var route = await routing.ResolveAsync(new DatabaseRouteRequest(app, identityScopeId), cancellationToken);
            return Ok(await store.ListGroupsAsync(route, tenant, app, offset, limit, cancellationToken));
        }

        // Deliberately identity-scope-only: sourceTenantId is not a tenant authorization route key.
        // The existing scope authorizer must approve group/write to change a shared definition.
        [HttpPost("~/api/v1/identity-scopes/{identityScopeId:guid}/applications/{applicationKey}/scoped-groups/{sourceTenantId:guid}/{groupId:guid}/enable")]
        [RequireAdministrationCapability(IdentityAccessAdministrationCapabilities.Resource, IdentityAccessAdministrationCapabilities.Groups, IdentityAccessAdministrationCapabilities.Write)]
        public async Task<IActionResult> Enable(Guid identityScopeId, string applicationKey, Guid sourceTenantId, Guid groupId,
            [FromBody] EnableScopedGroupRequest request, CancellationToken cancellationToken)
        {
            if (request.ExpectedVersion <= 0) return ApiProblems.BadRequest("Invalid group version");
            if (!storeFeature.TryGet(out var store) || !routingFeature.TryGet(out var routing))
                return ApiProblems.DirectoryAdministrationUnavailable();
            var app = new ApplicationKey(applicationKey);
            var group = new GroupReference(new TenantReference(identityScopeId, sourceTenantId), app, groupId);
            var route = await routing.ResolveAsync(new DatabaseRouteRequest(app, identityScopeId), cancellationToken);
            return await store.EnableScopedModeAsync(route, group, request.ExpectedVersion, cancellationToken)
                ? NoContent()
                : ApiProblems.Result(StatusCodes.Status409Conflict, "Scoped mode not enabled",
                    "The group must be active, non-template, unchanged, and have no legacy members.");
        }

        [HttpGet("resource-scopes/{resourceScopeId:guid}/group-memberships")]
        [RequireAdministrationCapability(IdentityAccessAdministrationCapabilities.Resource, IdentityAccessAdministrationCapabilities.GroupMemberships, IdentityAccessAdministrationCapabilities.Read)]
        public async Task<IActionResult> List(Guid identityScopeId, Guid tenantId, string applicationKey, Guid resourceScopeId,
            [FromQuery] int offset = 0, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
        {
            if (offset < 0 || limit is < 1 or > 200) return ApiProblems.BadRequest("Invalid page");
            if (!storeFeature.TryGet(out var store) || !routingFeature.TryGet(out var routing))
                return ApiProblems.DirectoryAdministrationUnavailable();
            var app = new ApplicationKey(applicationKey);
            var scope = new ResourceScopeReference(new TenantReference(identityScopeId, tenantId), app, resourceScopeId);
            var route = await routing.ResolveAsync(new DatabaseRouteRequest(app, identityScopeId), cancellationToken);
            return Ok(await store.ListAsync(route, scope, offset, limit, cancellationToken));
        }

        [HttpPost("resource-scopes/{resourceScopeId:guid}/group-memberships/{groupId:guid}/{tenantMembershipId:guid}")]
        [RequireAdministrationCapability(IdentityAccessAdministrationCapabilities.Resource, IdentityAccessAdministrationCapabilities.GroupMemberships, IdentityAccessAdministrationCapabilities.Write)]
        public async Task<IActionResult> Add(Guid identityScopeId, Guid tenantId, string applicationKey, Guid resourceScopeId,
            Guid groupId, Guid tenantMembershipId, [FromBody] AddScopedMembershipRequest request, CancellationToken cancellationToken)
        {
            if (request.ExpectedGroupVersion <= 0 || request.ExpectedScopeVersion <= 0 || request.ExpectedScopeModelVersion <= 0)
                return ApiProblems.BadRequest("Exact reviewed group and scope versions are required");
            if (!storeFeature.TryGet(out var store) || !routingFeature.TryGet(out var routing))
                return ApiProblems.DirectoryAdministrationUnavailable();
            if (!delegationFeature.TryGet(out var delegation) ||
                HttpContext.Features.Get<AdministrationRequestContextFeature>() is not { } context)
                return ApiProblems.AdministrationAuthorizationUnavailable();
            var app = new ApplicationKey(applicationKey);
            // Reuse the existing conservative full-group delegation guard in addition to
            // the route-scoped write authorization. No broadened delegation in this increment.
            var decision = await delegation.AuthorizeAssignmentAsync(context.Context, tenantId, app, groupId, cancellationToken);
            if (decision.Decision == AdministrationAccessDecision.Denied)
                return ApiProblems.Forbidden("Scoped group assignment delegation denied");
            if (decision.Decision != AdministrationAccessDecision.Allowed)
                return ApiProblems.AdministrationAuthorizationUnavailable();
            var tenant = new TenantReference(identityScopeId, tenantId);
            var group = new GroupReference(tenant, app, groupId);
            var scope = new ResourceScopeReference(tenant, app, resourceScopeId);
            var route = await routing.ResolveAsync(new DatabaseRouteRequest(app, identityScopeId), cancellationToken);
            return await store.AddAsync(route, group, tenantMembershipId, scope, request.ExpectedGroupVersion,
                request.ExpectedScopeVersion, request.ExpectedScopeModelVersion, cancellationToken)
                ? NoContent()
                : ApiProblems.Result(StatusCodes.Status409Conflict, "Scoped assignment not created",
                    "Refresh the exact group, active member and resource versions. An existing assignment is not duplicated.");
        }

        [HttpDelete("resource-scopes/{resourceScopeId:guid}/group-memberships/{groupId:guid}/{tenantMembershipId:guid}")]
        [RequireAdministrationCapability(IdentityAccessAdministrationCapabilities.Resource, IdentityAccessAdministrationCapabilities.GroupMemberships, IdentityAccessAdministrationCapabilities.Write)]
        public async Task<IActionResult> Remove(Guid identityScopeId, Guid tenantId, string applicationKey, Guid resourceScopeId,
            Guid groupId, Guid tenantMembershipId, CancellationToken cancellationToken)
        {
            if (!storeFeature.TryGet(out var store) || !routingFeature.TryGet(out var routing))
                return ApiProblems.DirectoryAdministrationUnavailable();
            var app = new ApplicationKey(applicationKey);
            var tenant = new TenantReference(identityScopeId, tenantId);
            var group = new GroupReference(tenant, app, groupId);
            var scope = new ResourceScopeReference(tenant, app, resourceScopeId);
            var route = await routing.ResolveAsync(new DatabaseRouteRequest(app, identityScopeId), cancellationToken);
            return await store.RemoveAsync(route, group, tenantMembershipId, scope, cancellationToken)
                ? NoContent()
                : ApiProblems.NotFound("Scoped group assignment not found");
        }
    }
}
