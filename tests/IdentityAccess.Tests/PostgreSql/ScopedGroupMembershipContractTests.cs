using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ScopedGroupMembershipContractTests
    {
        [Fact]
        public void Migration_is_additive_and_fences_both_assignment_modes()
        {
            var migration=Assert.Single(PostgreSqlSchemaMigrator.LoadMigrations(),m=>m.Version==38);
            Assert.Equal("0038_scoped_group_memberships.sql",migration.Name);
            Assert.Contains("membership_scope_mode smallint NOT NULL DEFAULT 1",migration.Sql,StringComparison.Ordinal);
            Assert.Contains("fk_group_memberships_legacy_mode",migration.Sql,StringComparison.Ordinal);
            Assert.Contains("fk_scoped_group_memberships_group",migration.Sql,StringComparison.Ordinal);
            Assert.Contains("resource_scope_id uuid NOT NULL",migration.Sql,StringComparison.Ordinal);
            Assert.Contains("scope_model_version integer NOT NULL",migration.Sql,StringComparison.Ordinal);
            Assert.Contains("ON UPDATE RESTRICT",migration.Sql,StringComparison.Ordinal);
            Assert.DoesNotContain("DROP TABLE",migration.Sql,StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("INSERT INTO identity_access.scoped_group_memberships",migration.Sql,StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task Foreign_route_or_resource_is_rejected_before_opening_a_connection()
        {
            var app=new ApplicationKey("fixture-app");
            var scope=Guid.NewGuid();
            var tenant=new TenantReference(scope,Guid.NewGuid());
            var group=new GroupReference(tenant,app,Guid.NewGuid());
            var route=new ResolvedDatabaseRoute(new DatabaseRouteRequest(app,scope),"identity-default",
                new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"),1,1);
            var store=new PostgreSqlScopedGroupMembershipStore(new MustNotOpenConnectionFactory());
            var token=TestContext.Current.CancellationToken;
            var foreign=new ResourceScopeReference(new TenantReference(scope,Guid.NewGuid()),app,Guid.NewGuid());
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.AddAsync(route,group,Guid.NewGuid(),foreign,1,1,1,token));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.RemoveAsync(route,group,Guid.NewGuid(),foreign,token));
            var wrongApp=new ApplicationKey("other-app");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.ListGroupsAsync(route,tenant,wrongApp,0,50,token));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.ListAsync(route,new ResourceScopeReference(tenant,wrongApp,Guid.NewGuid()),0,50,token));
        }
    }
}
