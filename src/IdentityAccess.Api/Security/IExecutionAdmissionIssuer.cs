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

    // A trusted issuer must reauthenticate within its transaction/fence and return
    // only a committed immutable admission or a refusal. No default implementation.
    internal interface IExecutionAdmissionIssuer
    {
        Task<ExecutionAdmissionReply> AdmitAsync(ExecutionAdmissionRequest request, CancellationToken cancellationToken);
    }
}
