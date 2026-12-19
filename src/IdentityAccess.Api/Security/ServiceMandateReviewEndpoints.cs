namespace IdentityAccess.Api.Security
{
    internal static partial class ServiceIdentityAdministrationHttpEndpoints
    {
        internal static void MapMandateReviews(WebApplication app, ServiceIdentityHostRuntime runtime,
            IEnumerable<ServiceMandatePlan> prepared)
        {
            if (runtime.Registry is null) throw new InvalidOperationException("Durable mandate registry required.");
            var plans = prepared.ToDictionary(p => p.Id);
            var group = app.MapGroup(BasePath + "/mandate-plans/{planId:guid}");
            group.MapPost("/preview", (HttpContext http, Guid planId, CancellationToken token) =>
                HandleAsync(http, planId, false, token));
            group.MapPost("/approve", (HttpContext http, Guid planId, CancellationToken token) =>
                HandleAsync(http, planId, true, token));

            Task<IResult> HandleAsync(HttpContext http, Guid id, bool approve, CancellationToken token) =>
                ExecuteAsync(http, runtime, async (admin, ct) =>
                {
                    if (admin.Mandates is not { } operations || !plans.TryGetValue(id, out var plan))
                        return await MandateUnavailable();
                    if (http.Request.QueryString.HasValue) throw new ArgumentException("Unexpected query.");
                    string? digest = null;
                    if (approve)
                    {
                        var body = await ServiceIdentityHttpRequest.ReadJsonAsync(http.Request, ["expectedDigest"], [], ct);
                        digest = ServiceIdentityHttpRequest.Text(body, "expectedDigest");
                    }
                    else await RequireEmptyBodyAsync(http, ct);
                    return await CompleteAsync(operations.ReviewAsync(http, plan, digest, ct),
                        review => new { approved = approve, review, impact = "CANDIDATE_SELECTION_ONLY", executionAuthority = "NOT_GRANTED" });
                }, token);
        }
    }
}
