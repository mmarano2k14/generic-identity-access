using IdentityAccess.Application.Authentication;

namespace IdentityAccess.Tests.Authorization
{
    /// <summary>Live human bearer validation is deliberately outside this composition fixture.</summary>
    internal sealed class ServiceIdentityPreparationOidcValidatorFixture : IOidcAccessTokenValidator
    {
        public OidcAccessTokenValidationResult Validate(string accessToken) =>
            throw new InvalidOperationException("The native composition fixture uses a trusted human context double.");
    }
}
