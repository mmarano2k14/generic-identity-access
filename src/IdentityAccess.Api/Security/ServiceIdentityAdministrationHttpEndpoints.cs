using System.Diagnostics;
using System.Text.Json;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Explicit HTTPS administration routes over the previously qualified human-only guards.
    /// Transport projections contain identifier metadata only, never authentication internals.
    /// </summary>
    internal static partial class ServiceIdentityAdministrationHttpEndpoints
    {
        internal const string BasePath = "/api/v1/identity-scopes/{identityScopeId:guid}/applications/{applicationKey}/service-identity";

        internal static void Map(WebApplication app, ServiceIdentityHostRuntime runtime)
        {
            var group = app.MapGroup(BasePath);

            group.MapGet("/principals", (HttpContext http, int? offset, int? limit, CancellationToken token) =>
                ExecuteAsync(http, runtime, (admin, ct) => CompleteAsync(
                    admin.Principals.ListAsync(http, offset ?? 0, limit ?? 50, ct),
                    rows => rows.Select(Principal).ToArray()), token));

            group.MapGet("/principals/{principalId:guid}", (HttpContext http, Guid principalId, CancellationToken token) =>
                ExecuteAsync(http, runtime, (admin, ct) => CompleteAsync(
                    admin.Principals.GetAsync(http, principalId, ct), Principal), token));

            group.MapPost("/principals", (HttpContext http, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request, ["displayName"], [], ct);
                    return await CompleteAsync(admin.Principals.RegisterAsync(http,
                        ServiceIdentityHttpRequest.Text(body, "displayName"), ct), Principal, 201);
                }, token));

            group.MapPost("/principals/{principalId:guid}/transition",
                (HttpContext http, Guid principalId, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    var body = await TransitionBodyAsync(http, ct);
                    var from = (ServicePrincipalStatus)ServiceIdentityHttpRequest.PositiveInt(body, "expectedStatus");
                    var to = (ServicePrincipalStatus)ServiceIdentityHttpRequest.PositiveInt(body, "nextStatus");
                    if (!ServicePrincipalLifecycle.CanTransition(from, to))
                        throw new ArgumentException("Invalid principal transition.");
                    return await CompleteAsync(admin.Principals.TransitionAsync(http, principalId, from, to,
                        ServiceIdentityHttpRequest.PositiveLong(body, "expectedVersion"), ct), Principal);
                }, token));

            group.MapGet("/clients/{clientId}", (HttpContext http, string clientId, CancellationToken token) =>
                ExecuteAsync(http, runtime, (admin, ct) => CompleteAsync(
                    admin.Clients.GetClientAsync(http, clientId, ct), Client), token));

            group.MapPost("/clients/{clientId}/register", (HttpContext http, string clientId, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    await RequireEmptyBodyAsync(http, ct);
                    return await CompleteAsync(admin.Clients.RegisterClientAsync(http, clientId, ct), Client, 201);
                }, token));

            group.MapPost("/clients/{clientId}/transition", (HttpContext http, string clientId, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    var body = await TransitionBodyAsync(http, ct);
                    var from = (ServiceClientStatus)ServiceIdentityHttpRequest.PositiveInt(body, "expectedStatus");
                    var to = (ServiceClientStatus)ServiceIdentityHttpRequest.PositiveInt(body, "nextStatus");
                    if (!ServiceClientLifecycle.CanTransition(from, to))
                        throw new ArgumentException("Invalid client transition.");
                    return await CompleteAsync(admin.Clients.TransitionClientAsync(http, clientId, from, to,
                        ServiceIdentityHttpRequest.PositiveLong(body, "expectedVersion"), ct), Client);
                }, token));

            group.MapGet("/clients/{clientId}/keys/{keyId:guid}",
                (HttpContext http, string clientId, Guid keyId, CancellationToken token) =>
                ExecuteAsync(http, runtime, (admin, ct) => CompleteAsync(
                    admin.Clients.GetKeyAsync(http, clientId, keyId, ct), Key), token));

            group.MapPost("/clients/{clientId}/keys", (HttpContext http, string clientId, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request,
                        ["publicKeyDer", "notBefore", "expiresAt"], [], ct);
                    var encoded = ServiceIdentityHttpRequest.Text(body, "publicKeyDer");
                    if (encoded.Length > 1368)
                        throw new ArgumentException("Public verification material exceeds the profile.");
                    var bytes = Convert.FromBase64String(encoded);
                    if (Convert.ToBase64String(bytes) != encoded)
                        throw new ArgumentException("Canonical public verification material is required.");
                    return await CompleteAsync(admin.Clients.RegisterKeyAsync(http, clientId, bytes,
                        ServiceIdentityHttpRequest.Timestamp(body, "notBefore"),
                        ServiceIdentityHttpRequest.Timestamp(body, "expiresAt"), ct), Key, 201);
                }, token));

            group.MapPost("/clients/{clientId}/keys/{keyId:guid}/transition",
                (HttpContext http, string clientId, Guid keyId, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    var body = await TransitionBodyAsync(http, ct);
                    var from = (ServiceClientKeyStatus)ServiceIdentityHttpRequest.PositiveInt(body, "expectedStatus");
                    var to = (ServiceClientKeyStatus)ServiceIdentityHttpRequest.PositiveInt(body, "nextStatus");
                    if (!ServiceClientLifecycle.CanTransitionKey(from, to))
                        throw new ArgumentException("Invalid key transition.");
                    return await CompleteAsync(admin.Clients.TransitionKeyAsync(http, clientId, keyId, from, to,
                        ServiceIdentityHttpRequest.PositiveLong(body, "expectedVersion"), ct), Key);
                }, token));

            // targetTenantId is a target coordinate, not the authenticated administrator's tenant route.
            const string assignments = "/principals/{principalId:guid}/tenants/{targetTenantId:guid}/assignments";
            group.MapGet(assignments,
                (HttpContext http, Guid principalId, Guid targetTenantId, int? offset, int? limit, CancellationToken token) =>
                ExecuteAsync(http, runtime, (admin, ct) => CompleteAsync(
                    admin.Assignments.ListAsync(http, principalId, targetTenantId, offset ?? 0, limit ?? 50, ct),
                    rows => rows.Select(Assignment).ToArray()), token));

            group.MapGet(assignments + "/{assignmentId:guid}",
                (HttpContext http, Guid principalId, Guid targetTenantId, Guid assignmentId, Guid policyId,
                    int policyVersion, int modelVersion, Guid? resourceScopeId, CancellationToken token) =>
                ExecuteAsync(http, runtime, (admin, ct) => CompleteAsync(admin.Assignments.GetAsync(http,
                    Coordinates(admin.Request, principalId, targetTenantId, assignmentId, policyId,
                        policyVersion, modelVersion, resourceScopeId), ct), Assignment), token));

            group.MapPost(assignments, (HttpContext http, Guid principalId, Guid targetTenantId, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request,
                        ["policyId", "policyVersion", "modelVersion"], ["resourceScopeId"], ct);
                    return await CompleteAsync(admin.Assignments.RegisterAsync(http, principalId, targetTenantId,
                        ServiceIdentityHttpRequest.Id(body, "policyId"),
                        ServiceIdentityHttpRequest.PositiveInt(body, "policyVersion"),
                        ServiceIdentityHttpRequest.PositiveInt(body, "modelVersion"),
                        ServiceIdentityHttpRequest.OptionalId(body, "resourceScopeId"), ct), Assignment, 201);
                }, token));

            group.MapPost(assignments + "/{assignmentId:guid}/transition",
                (HttpContext http, Guid principalId, Guid targetTenantId, Guid assignmentId, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request,
                        ["policyId", "policyVersion", "modelVersion", "expectedStatus", "nextStatus", "expectedVersion"],
                        ["resourceScopeId"], ct);
                    var from = (ServicePolicyAssignmentStatus)ServiceIdentityHttpRequest.PositiveInt(body, "expectedStatus");
                    var to = (ServicePolicyAssignmentStatus)ServiceIdentityHttpRequest.PositiveInt(body, "nextStatus");
                    if (!ServicePolicyAssignmentRegistration.CanTransition(from, to))
                        throw new ArgumentException("Invalid assignment transition.");
                    var assignment = Coordinates(admin.Request, principalId, targetTenantId, assignmentId,
                        ServiceIdentityHttpRequest.Id(body, "policyId"),
                        ServiceIdentityHttpRequest.PositiveInt(body, "policyVersion"),
                        ServiceIdentityHttpRequest.PositiveInt(body, "modelVersion"),
                        ServiceIdentityHttpRequest.OptionalId(body, "resourceScopeId"));
                    return await CompleteAsync(admin.Assignments.TransitionAsync(http, assignment, from, to,
                        ServiceIdentityHttpRequest.PositiveLong(body, "expectedVersion"), ct), Assignment);
                }, token));

            group.MapGet("/clients/{clientId}/tokens",
                (HttpContext http, string clientId, int? offset, int? limit, CancellationToken token) =>
                ExecuteAsync(http, runtime, (admin, ct) => CompleteAsync(
                    admin.Tokens.ListAsync(http, clientId, offset ?? 0, limit ?? 50, ct),
                    rows => rows.Select(Token).ToArray()), token));

            group.MapGet("/clients/{clientId}/tokens/{tokenId:guid}",
                (HttpContext http, string clientId, Guid tokenId, CancellationToken token) =>
                ExecuteAsync(http, runtime, (admin, ct) => CompleteAsync(
                    admin.Tokens.GetAsync(http, clientId, tokenId, ct), Token), token));

            group.MapPost("/clients/{clientId}/tokens/{tokenId:guid}/revoke",
                (HttpContext http, string clientId, Guid tokenId, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    await RequireEmptyBodyAsync(http, ct);
                    return await CompleteAsync(admin.Tokens.RevokeAsync(http, clientId, tokenId, ct), Token);
                }, token));

            if (runtime.Registry is not null)
            {
                const string mandates = "/mandates/{mandateId:guid}";
                group.MapGet("/mandates", (HttpContext http, Guid? principalId, int? offset, int? limit, CancellationToken token) =>
                    ExecuteAsync(http, runtime, (admin, ct) => admin.Mandates is { } operations
                        ? CompleteAsync(operations.ListAsync(http, principalId, offset ?? 0, limit ?? 50, ct),
                            rows => rows.Select(row => new
                            {
                                template = MandateTemplate(row.Template),
                                head = row.Head is null ? null : Mandate(row.Head)
                            }).ToArray())
                        : MandateUnavailable(), token));
                group.MapGet(mandates, (HttpContext http, Guid mandateId, CancellationToken token) =>
                    ExecuteAsync(http, runtime, (admin, ct) => admin.Mandates is { } operations
                        ? CompleteAsync(operations.GetAsync(http, mandateId, ct), Mandate)
                        : MandateUnavailable(), token));

                group.MapPost(mandates + "/import", (HttpContext http, Guid mandateId, CancellationToken token) =>
                    ExecuteAsync(http, runtime, async (admin, ct) =>
                    {
                        if (admin.Mandates is not { } operations) return await MandateUnavailable();
                        var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request, ["expectedVersion"], [], ct);
                        return await CompleteAsync(operations.ImportAsync(http, mandateId,
                            ServiceIdentityHttpRequest.PositiveInt(body, "expectedVersion"), ct), Mandate, 201);
                    }, token));

                group.MapPost(mandates + "/renew", (HttpContext http, Guid mandateId, CancellationToken token) =>
                    ExecuteAsync(http, runtime, async (admin, ct) =>
                    {
                        if (admin.Mandates is not { } operations) return await MandateUnavailable();
                        var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request,
                            ["expectedRevision", "expectedVersion", "validity"], ["expiresAt"], ct);
                        var hasEnd = body.TryGetProperty("expiresAt", out _);
                        DateTimeOffset? end = ServiceIdentityHttpRequest.Text(body, "validity") switch
                        {
                            "permanent" when !hasEnd => null,
                            "limited" when hasEnd && ServiceIdentityHttpRequest.Text(body, "expiresAt").EndsWith('Z')
                                => ServiceIdentityHttpRequest.Timestamp(body, "expiresAt"),
                            _ => throw new ArgumentException("Explicit mandate validity required.")
                        };
                        return await CompleteAsync(operations.RenewAsync(http, mandateId,
                            ServiceIdentityHttpRequest.PositiveLong(body, "expectedRevision"),
                            ServiceIdentityHttpRequest.PositiveInt(body, "expectedVersion"),
                            new ReviewedMandateValidity(end), ct), Mandate);
                    }, token));

                group.MapPost(mandates + "/successor", (HttpContext http, Guid mandateId, CancellationToken token) =>
                    ExecuteAsync(http, runtime, async (admin, ct) =>
                    {
                        if (admin.Mandates is not { } operations) return await MandateUnavailable();
                        var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request,
                            ["expectedRevision", "expectedVersion", "durationMinutes"], [], ct);
                        return await CompleteAsync(operations.SuccessorAsync(http, mandateId,
                            ServiceIdentityHttpRequest.PositiveLong(body, "expectedRevision"),
                            ServiceIdentityHttpRequest.PositiveInt(body, "expectedVersion"),
                            ServiceIdentityHttpRequest.PositiveInt(body, "durationMinutes"), ct), Mandate);
                    }, token));

                group.MapPost(mandates + "/revoke", (HttpContext http, Guid mandateId, CancellationToken token) =>
                    ExecuteAsync(http, runtime, async (admin, ct) =>
                    {
                        if (admin.Mandates is not { } operations) return await MandateUnavailable();
                        var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request,
                            ["expectedRevision", "expectedVersion"], [], ct);
                        return await CompleteAsync(operations.RevokeAsync(http, mandateId,
                            ServiceIdentityHttpRequest.PositiveLong(body, "expectedRevision"),
                            ServiceIdentityHttpRequest.PositiveInt(body, "expectedVersion"), ct), Mandate);
                    }, token));
            }
        }

        private static Task<IResult> MandateUnavailable() =>
            Task.FromResult<IResult>(Results.Problem(statusCode: 404, title: "Mandate administration unavailable."));

        private static async Task<IResult> ExecuteAsync(HttpContext http, ServiceIdentityHostRuntime runtime,
            Func<ServiceIdentityAdministration, CancellationToken, Task<IResult>> execute, CancellationToken token)
        {
            ServiceIdentityHttpRequest.Protect(http);
            if (!http.Request.IsHttps)
                return Results.Problem(statusCode: 400, title: "HTTPS is required.");
            if (!HasHumanCredentialTransport(http.Request))
                return Results.Problem(statusCode: 401, title: "Human administration authentication required.");

            using var activity = Activity.Current is null ? new Activity("service-identity-administration").Start() : null;
            try
            {
                token.ThrowIfCancellationRequested();
                if (!Guid.TryParse(Convert.ToString(http.Request.RouteValues["identityScopeId"],
                        System.Globalization.CultureInfo.InvariantCulture), out var scope) || scope == Guid.Empty)
                    return Results.Problem(statusCode: 400, title: "Invalid service identity scope.");
                var application = new ApplicationKey(Convert.ToString(http.Request.RouteValues["applicationKey"],
                    System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
                var admin = runtime.FindAdministration(new DatabaseRouteRequest(application, scope));
                if (admin is null)
                    return Results.Problem(statusCode: 404, title: "Service identity administration unavailable for this route.");
                return await execute(admin, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (IdentityConcurrencyException)
            {
                return Results.Problem(statusCode: 409, title: "Service identity mutation conflict.");
            }
            catch (Exception error) when (error is ArgumentException or FormatException or JsonException)
            {
                return Results.Problem(statusCode: 400, title: "Invalid service identity request.");
            }
            catch
            {
                // Preserve fail-closed behavior without exposing credential or provider details.
                return Results.Problem(statusCode: 503, title: "Service identity administration unavailable.");
            }
        }

        private static bool HasHumanCredentialTransport(HttpRequest request)
        {
            var headers = request.Headers["Authorization"];
            if (headers.Count != 1 || headers[0] is not { } authorization)
                return false;
            const string bearerPrefix = "Bearer ";
            const string sessionPrefix = "IdentitySession ";
            if (authorization.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var bearer = authorization[bearerPrefix.Length..];
                return bearer.Length > 0 && !bearer.Any(char.IsWhiteSpace) &&
                    !bearer.StartsWith("sat1_", StringComparison.OrdinalIgnoreCase) &&
                    !request.Headers.ContainsKey("X-Identity-Access-Client") &&
                    !request.Headers.ContainsKey("X-Identity-Access-Session");
            }
            if (!authorization.StartsWith(sessionPrefix, StringComparison.Ordinal))
                return false;
            var session = authorization[sessionPrefix.Length..];
            return session.Length > 0 && !session.Any(char.IsWhiteSpace) &&
                !session.StartsWith("sat1_", StringComparison.OrdinalIgnoreCase) &&
                request.Headers["X-Identity-Access-Client"].Count == 1 &&
                request.Headers["X-Identity-Access-Session"].Count == 1;
        }

        private static async Task<IResult> CompleteAsync<T>(
            ValueTask<(AdministrationAccessResult Access, T? Value)> pending,
            Func<T, object> project, int success = 200) where T : class
        {
            var result = await pending.ConfigureAwait(false);
            return result.Access.Decision switch
            {
                AdministrationAccessDecision.Allowed when result.Value is not null =>
                    Results.Json(project(result.Value), statusCode: success),
                AdministrationAccessDecision.Allowed =>
                    Results.Problem(statusCode: 404, title: "Service identity record not found."),
                AdministrationAccessDecision.Unauthenticated =>
                    Results.Problem(statusCode: 401, title: "Human administration authentication required."),
                AdministrationAccessDecision.Denied =>
                    Results.Problem(statusCode: 403, title: "Service identity administration denied."),
                _ => Results.Problem(statusCode: 503, title: "Service identity administration unavailable.")
            };
        }

        private static Task<JsonElement> TransitionBodyAsync(HttpContext http, CancellationToken token) =>
            ServiceIdentityHttpRequest.ReadJsonAsync(http.Request, ["expectedStatus", "nextStatus", "expectedVersion"], [], token);

        private static async Task RequireEmptyBodyAsync(HttpContext http, CancellationToken token)
        {
            if ((await ServiceIdentityHttpRequest.ReadBodyAsync(http.Request, token).ConfigureAwait(false)).Length != 0)
                throw new ArgumentException("This operation does not accept a body.");
        }

        private static ServicePolicyAssignment Coordinates(DatabaseRouteRequest route, Guid principalId, Guid tenantId,
            Guid assignmentId, Guid policyId, int policyVersion, int modelVersion, Guid? resourceScopeId)
        {
            var tenant = new TenantReference(route.IdentityScopeId, tenantId);
            return new ServicePolicyAssignment(assignmentId,
                new ServicePrincipalReference(route.IdentityScopeId, principalId), tenant, route.Application,
                new ManagedPolicyVersionReference(new ManagedPolicyReference(route.IdentityScopeId, route.Application, policyId),
                    policyVersion),
                new ApplicationSecurityModelReference(route.IdentityScopeId, route.Application, modelVersion),
                resourceScopeId is { } resource ? new ResourceScopeReference(tenant, route.Application, resource) : null);
        }

        private static object Principal(VersionedRecord<ServicePrincipal> row) => new
        {
            identityScopeId = row.Value.Reference.IdentityScopeId,
            applicationKey = row.Value.Application.Value,
            servicePrincipalId = row.Value.Reference.ServicePrincipalId,
            displayName = row.Value.DisplayName,
            status = (int)row.Value.Status,
            version = row.Version
        };

        private static object Client(VersionedRecord<ServiceClientRegistration> row) => new
        {
            identityScopeId = row.Value.Principal.IdentityScopeId,
            applicationKey = row.Value.Application.Value,
            servicePrincipalId = row.Value.Principal.ServicePrincipalId,
            registrationId = row.Value.RegistrationId,
            clientId = row.Value.ClientId,
            status = (int)row.Value.Status,
            version = row.Version
        };

        private static object Key(VersionedRecord<ServiceClientKeyRegistration> row) => new
        {
            identityScopeId = row.Value.Principal.IdentityScopeId,
            applicationKey = row.Value.Application.Value,
            servicePrincipalId = row.Value.Principal.ServicePrincipalId,
            registrationId = row.Value.ClientRegistrationId,
            keyId = row.Value.KeyId,
            publicKeySha256 = row.Value.PublicKeySha256,
            notBefore = row.Value.NotBefore,
            expiresAt = row.Value.ExpiresAt,
            status = (int)row.Value.Status,
            version = row.Version
        };

        private static object Assignment(VersionedRecord<ServicePolicyAssignmentRegistration> row)
        {
            var value = row.Value.Assignment;
            return new
            {
                identityScopeId = value.Principal.IdentityScopeId,
                applicationKey = value.Application.Value,
                servicePrincipalId = value.Principal.ServicePrincipalId,
                tenantId = value.Tenant.TenantId,
                assignmentId = value.AssignmentId,
                policyId = value.PolicyVersion.Policy.PolicyId,
                policyVersion = value.PolicyVersion.Version,
                modelVersion = value.Model.Version,
                resourceScopeId = value.TargetScope?.ResourceScopeId,
                status = (int)row.Value.Status,
                version = row.Version
            };
        }

        private static object MandateTemplate(ServiceOperationMandate value) => new
        {
            mandateId = value.MandateId,
            mandateVersion = value.Version,
            identityScopeId = value.Placement.Principal.IdentityScopeId,
            applicationKey = value.Placement.Application.Value,
            servicePrincipalId = value.Placement.Principal.ServicePrincipalId,
            clientId = value.Placement.ClientId,
            operationKey = value.Operation.OperationKey,
            modelVersion = value.Operation.Model.Version,
            manifestSha256 = value.Operation.ManifestSha256,
            tenantId = value.Target.Tenant.TenantId,
            resourceScopeId = value.Target.ResourceScopeId,
            scopeType = value.ScopeType.Value,
            externalResourceId = value.ExternalResourceId,
            notBefore = value.NotBefore,
            expiresAt = value.ExpiresAt
        };

        private static object Mandate(ServiceOperationMandateHead value) => new
        {
            mandateId = value.MandateId,
            revision = value.Revision,
            mandateVersion = value.Version,
            eventKind = value.EventKind.ToString().ToLowerInvariant(),
            identityScopeId = value.Placement.Principal.IdentityScopeId,
            applicationKey = value.Placement.Application.Value,
            servicePrincipalId = value.Placement.Principal.ServicePrincipalId,
            clientId = value.Placement.ClientId,
            operationKey = value.OperationKey,
            modelVersion = value.Model.Version,
            manifestSha256 = value.ManifestSha256,
            tenantId = value.Target.Tenant.TenantId,
            resourceScopeId = value.Target.ResourceScopeId,
            scopeType = value.ScopeType.Value,
            externalResourceId = value.ExternalResourceId,
            notBefore = value.NotBefore,
            expiresAt = value.ExpiresAt,
            recordedAt = value.RecordedAt
        };

        private static object Token(ServiceAccessTokenAdministrationRecord value) => new
        {
            tokenId = value.TokenId,
            identityScopeId = value.Placement.Principal.IdentityScopeId,
            applicationKey = value.Placement.Application.Value,
            servicePrincipalId = value.Placement.Principal.ServicePrincipalId,
            registrationId = value.Placement.RegistrationId,
            clientId = value.Placement.ClientId,
            keyId = value.KeyId,
            issuedAt = value.IssuedAt,
            expiresAt = value.ExpiresAt,
            revokedAt = value.RevokedAt
        };
    }
}
