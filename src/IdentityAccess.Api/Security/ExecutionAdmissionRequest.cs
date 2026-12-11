using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityAccess.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityAccess.Api.Security
{

    internal sealed record ExecutionAdmissionRequest(
        AdministrationRequestContext Session, ResourceScopeReference Target, JsonElement Query,
        Func<CancellationToken, Task<bool>> ReauthenticateAsync);
}
