using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Rbac;

namespace IdentityAccess.Api.Security
{
    /// <summary>Explicit Development/Testing-only internal preparation registration.</summary>
    internal static class ServiceIdentityHostRegistration
    {
        internal static void AddServiceIdentityPreparation(this WebApplicationBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            var section = builder.Configuration.GetSection("IdentityAccess:ServiceIdentity");
            if (!ServiceIdentityHostConfiguration.IsEnabled(section))
                return;
            if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
                throw new InvalidOperationException("Service identity preparation is restricted to Development and Testing.");

            var services = builder.Services;
            Require<IDatabaseRouteResolver>(services);
            Require<IIdentityDatabaseConnectionFactory>(services);
            Require<IApplicationSecurityCatalogStore>(services);
            Require<OidcOptions>(services);
            Require<IAuthenticationClientRegistry>(services);
            Require<IOidcAccessTokenValidator>(services);
            Require<IAdministrationRequestContextResolver>(services);
            Require<AdministrationAuthorizationOptions>(services);
            Require<IIdentityScopeAuthorizationService>(services);
            Require<IRbacAuthorizationAdapter>(services);
            Require<RbacTrnCompiler>(services);
            Require<TimeProvider>(services);

            services.AddSingleton<IServiceClientPublicKeyValidator, RsaServiceClientPublicKeyValidator>();
            services.AddStagedServiceIdentityStores();
            services.AddSingleton(provider => new ServiceIdentityHostPreparation(provider, section));
        }

        internal static async Task PrepareServiceIdentityAsync(this WebApplication app, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(app);
            var preparation = app.Services.GetService<ServiceIdentityHostPreparation>();
            if (preparation is null)
                return;

            await preparation.PrepareAsync(cancellationToken).ConfigureAwait(false);
        }

        private static void Require<T>(IServiceCollection services)
        {
            if (!services.Any(descriptor => descriptor.ServiceType == typeof(T)))
                throw new InvalidOperationException("Service identity preparation requires configured server dependency: " + typeof(T).Name);
        }
    }
}
