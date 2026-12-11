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
    // Service enrollment is a trusted composition input. It is not a user grant.
    // Deliberately local-only for the existing Development/Testing host.
    internal sealed class ExecutionAdmissionIngressPolicy
    {
        private readonly int localPort;
        private readonly X509Certificate2 trustedClientRoot;
        private readonly string clientLeafSha256;
        internal ApplicationKey Application { get; }
        internal Guid IdentityScopeId { get; }
        internal string ClientId { get; }
        internal string AuthenticationContextKey { get; }

        internal ExecutionAdmissionIngressPolicy(
            int localPort, ApplicationKey application, Guid identityScopeId,
            string clientId, string authenticationContextKey,
            X509Certificate2 trustedClientRoot, string clientLeafSha256)
        {
            this.localPort = localPort;
            this.trustedClientRoot = trustedClientRoot;
            this.clientLeafSha256 = clientLeafSha256;
            Application = application;
            IdentityScopeId = identityScopeId;
            ClientId = clientId;
            AuthenticationContextKey = authenticationContextKey;
        }

        internal bool AcceptsCertificate(X509Certificate2? certificate)
        {
            if (certificate is null || localPort is < 1 or > 65535 ||
                IdentityScopeId == Guid.Empty || !ExecutionAdmissionEndpoint.IsHash(clientLeafSha256)) return false;
            try
            {
                var expected = Convert.FromHexString(clientLeafSha256);
                if (!CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), expected)) return false;
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(trustedClientRoot);
                chain.ChainPolicy.DisableCertificateDownloads = true;
                // Exact leaf enrollment + local CA only. No claim of CRL/OCSP qualification.
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
                return chain.Build(certificate);
            }
            catch (CryptographicException) { return false; }
        }

        internal bool AcceptsConnection(HttpContext http)
        {
            // No forwarded certificate, header-provided service identity or token fallback.
            if (!http.Request.IsHttps || http.Connection.LocalPort != localPort ||
                !IPAddress.IsLoopback(http.Connection.RemoteIpAddress ?? IPAddress.None) ||
                !IPAddress.IsLoopback(http.Connection.LocalIpAddress ?? IPAddress.None) ||
                http.Features.Get<ITlsConnectionFeature>() is not { } tls ||
                http.Request.Headers.ContainsKey("X-Forwarded-Client-Cert") ||
                http.Request.Headers.ContainsKey("X-Client-Cert") ||
                http.Request.Headers.ContainsKey("X-Qualification-Nonce")) return false;
            return AcceptsCertificate(tls.ClientCertificate);
        }
    }
}
