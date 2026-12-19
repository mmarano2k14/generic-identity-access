using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Authentication.Mfa;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Storage;
using IdentityAccess.Application.Security;
using IdentityAccess.Infrastructure.PostgreSql.Authentication;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Infrastructure.PostgreSql.Secrets;
using IdentityAccess.Infrastructure.PostgreSql.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityAccess.Infrastructure.PostgreSql
{
    /// <summary>
    /// Registers PostgreSQL persistence, routing-secret resolution, connection management, and
    /// storage contracts from trusted server configuration.
    /// </summary>
    public static class PostgreSqlServiceCollectionExtensions
    {
        /// <summary>
        /// Adds PostgreSQL persistence when the supplied configuration explicitly enables it.
        /// </summary>
        /// <param name="services">The server service collection.</param>
        /// <param name="section">The <c>IdentityAccess:PostgreSql</c> configuration section.</param>
        /// <returns>The original service collection.</returns>
        public static IServiceCollection AddIdentityAccessPostgreSql(
            this IServiceCollection services,
            IConfigurationSection section)
            => AddIdentityAccessPostgreSql(services, section, null);

        /// <summary>Adds PostgreSQL with an explicitly selected configuration-only secret provider.</summary>
        public static IServiceCollection AddIdentityAccessPostgreSql(
            this IServiceCollection services,
            IConfigurationSection section,
            IConfigurationSection? connectionStrings)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(section);

            var enabledValue = section["Enabled"];
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Enabled",
                "MinimumPoolSize",
                "MaximumPoolSize",
                "ConnectionTimeoutSeconds",
                "CommandTimeoutSeconds"
            };

            if (section.GetChildren().Any(child => !allowed.Contains(child.Key)))
            {
                throw new PostgreSqlStorageException(
                    PostgreSqlStorageFailure.InvalidConfiguration);
            }

            if (enabledValue is null or "false")
            {
                if (section.GetChildren().Any(
                    child => !string.Equals(
                        child.Key,
                        "Enabled",
                        StringComparison.OrdinalIgnoreCase)))
                {
                    throw new PostgreSqlStorageException(
                        PostgreSqlStorageFailure.InvalidConfiguration);
                }

                return services;
            }

            if (!string.Equals(enabledValue, "true", StringComparison.Ordinal))
            {
                throw new PostgreSqlStorageException(
                    PostgreSqlStorageFailure.InvalidConfiguration);
            }

            var options = new PostgreSqlStorageOptions
            {
                MinimumPoolSize = ReadInt(
                    section,
                    "MinimumPoolSize",
                    PostgreSqlStorageOptions.DefaultMinimumPoolSize),
                MaximumPoolSize = ReadInt(
                    section,
                    "MaximumPoolSize",
                    PostgreSqlStorageOptions.DefaultMaximumPoolSize),
                ConnectionTimeoutSeconds = ReadInt(
                    section,
                    "ConnectionTimeoutSeconds",
                    PostgreSqlStorageOptions.DefaultConnectionTimeoutSeconds),
                CommandTimeoutSeconds = ReadInt(
                    section,
                    "CommandTimeoutSeconds",
                    PostgreSqlStorageOptions.DefaultCommandTimeoutSeconds)
            };

            options.Validate();

            services.AddSingleton(options);
            if (connectionStrings is null)
                services.AddSingleton<IConnectionSecretResolver, EnvironmentConnectionSecretResolver>();
            else
                services.AddSingleton<IConnectionSecretResolver>(
                    new ConfigurationConnectionSecretResolver(connectionStrings));
            services.AddSingleton<PostgreSqlConnectionFactory>();
            services.AddSingleton<IIdentityDatabaseConnectionFactory>(
                provider => provider.GetRequiredService<PostgreSqlConnectionFactory>());
            services.AddSingleton<IIdentitySchemaMigrator, PostgreSqlSchemaMigrator>();
            services.AddSingleton<IUserDirectoryStore, PostgreSqlUserDirectoryStore>();
            services.AddSingleton<ITenantDirectoryStore, PostgreSqlTenantDirectoryStore>();
            services.AddSingleton<ITenantMembershipStore, PostgreSqlTenantMembershipStore>();
            services.AddSingleton<ITenantUserReadStore, PostgreSqlTenantUserReadStore>();
            services.AddSingleton<IUserGroupStore, PostgreSqlUserGroupStore>();
            services.AddSingleton<IGroupMembershipStore, PostgreSqlGroupMembershipStore>();
            services.AddSingleton<IGroupMembershipMutationStore, PostgreSqlGroupMembershipMutationStore>();
            services.AddSingleton<IScopedGroupMembershipStore, PostgreSqlScopedGroupMembershipStore>();
            services.AddSingleton<IApplicationSecurityModelStore, PostgreSqlApplicationSecurityModelStore>();
            services.AddSingleton<IApplicationSecurityCatalogStore, PostgreSqlApplicationSecurityCatalogStore>();
            services.AddSingleton<IManagedPolicyStore, PostgreSqlManagedPolicyStore>();
            services.AddSingleton<IManagedPolicyVersionStore, PostgreSqlManagedPolicyVersionStore>();
            services.AddSingleton<IManagedPolicyStatementStore, PostgreSqlManagedPolicyStatementStore>();
            services.AddSingleton<IManagedGroupPolicyBindingStore, PostgreSqlManagedGroupPolicyBindingStore>();
            services.AddSingleton<IManagedGroupPolicyBindingMutationStore, PostgreSqlManagedGroupPolicyBindingMutationStore>();
            services.AddSingleton<IApplicationScopeTypeStore, PostgreSqlApplicationScopeTypeStore>();
            services.AddSingleton<IResourceScopeStore, PostgreSqlResourceScopeStore>();
            services.AddSingleton<IAssignedCapabilityReader, PostgreSqlAssignedCapabilityReader>();
            services.AddSingleton<IGroupCapabilityGrantReader, PostgreSqlGroupCapabilityGrantReader>();
            services.AddSingleton<IIdentityScopeAssignedCapabilityReader, PostgreSqlIdentityScopeAssignedCapabilityReader>();
            services.AddSingleton<IIdentityScopeAdministrationGroupStore, PostgreSqlIdentityScopeAdministrationGroupStore>();
            services.AddSingleton<IIdentityScopeAdministrationMembershipStore, PostgreSqlIdentityScopeAdministrationMembershipStore>();
            services.AddSingleton<IIdentityScopeAdministrationPolicyStore, PostgreSqlIdentityScopeAdministrationPolicyStore>();
            services.AddSingleton<IIdentityScopeAdministrationPolicyStatementStore, PostgreSqlIdentityScopeAdministrationPolicyStatementStore>();
            services.AddSingleton<IIdentityScopeAdministrationBindingStore, PostgreSqlIdentityScopeAdministrationBindingStore>();
            services.AddSingleton<IPasswordCredentialStore, PostgreSqlPasswordCredentialStore>();
            services.AddSingleton<ICredentialMutationStore, PostgreSqlCredentialMutationStore>();
            services.AddSingleton<IAuthenticationSessionStore, PostgreSqlAuthenticationSessionStore>();
            services.AddSingleton<IOidcAuthorizationCodeStore, PostgreSqlOidcAuthorizationCodeStore>();
            services.AddSingleton<IOidcRefreshTokenStore, PostgreSqlOidcRefreshTokenStore>();
            services.AddSingleton<IMfaPolicyStore, PostgreSqlMfaPolicyStore>();
            services.AddSingleton<IUserAuthenticatorStore, PostgreSqlUserAuthenticatorStore>();
            services.AddSingleton<ISecurityAuditWriter, PostgreSqlSecurityAuditWriter>();
            services.AddSingleton<ISecurityAuditReader, PostgreSqlSecurityAuditReader>();

            return services;
        }

        /// <summary>
        /// Explicitly registers the staged service-identity storage contracts for host preparation.
        /// The ordinary migration contract uses the complete canonical identity schema.
        /// Callers must separately verify that schema before using these services.
        /// </summary>
        public static IServiceCollection AddStagedServiceIdentityStores(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            if (!services.Any(d => d.ServiceType == typeof(IIdentityDatabaseConnectionFactory)) ||
                !services.Any(d => d.ServiceType == typeof(IServiceClientPublicKeyValidator)))
                throw new InvalidOperationException("Staged service identity requires PostgreSQL and a trusted public key validator.");

            services.AddSingleton<IServiceIdentitySchemaReadinessProbe, PostgreSqlServiceIdentitySchemaReadinessProbe>();
            services.AddSingleton<IServicePrincipalDirectoryStore, PostgreSqlServicePrincipalDirectoryStore>();
            services.AddSingleton<IServiceClientDirectoryStore, PostgreSqlServiceClientDirectoryStore>();
            services.AddSingleton<IServiceAssertionReplayStore, PostgreSqlServiceAssertionReplayStore>();
            services.AddSingleton<IServiceAccessTokenStore, PostgreSqlServiceAccessTokenStore>();
            services.AddSingleton<IServicePolicyAssignmentStore, PostgreSqlServicePolicyAssignmentStore>();
            services.AddSingleton<IServiceAssignedCapabilityReader, PostgreSqlServiceAssignedCapabilityReader>();
            services.AddSingleton<IServiceAuthorizationAuditWriter, PostgreSqlServiceAuthorizationAuditWriter>();
            services.AddSingleton<IServiceAccessTokenAdministrationStore, PostgreSqlServiceAccessTokenAdministrationStore>();
            services.AddSingleton<IServiceOperationMandateStore, PostgreSqlServiceOperationMandateStore>();
            services.AddSingleton<IServiceOperationMandateAdministrationStore, PostgreSqlServiceOperationMandateAdministrationStore>();
            return services;
        }

        private static int ReadInt(
            IConfigurationSection section,
            string key,
            int fallback)
        {
            var value = section[key];

            if (value is null)
            {
                return fallback;
            }

            if (!int.TryParse(value, out var parsed))
            {
                throw new PostgreSqlStorageException(
                    PostgreSqlStorageFailure.InvalidConfiguration);
            }

            return parsed;
        }
    }
}
