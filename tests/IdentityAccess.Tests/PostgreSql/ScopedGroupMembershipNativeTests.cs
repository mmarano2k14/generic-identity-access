#if SCOPED_GROUP_MEMBERSHIP_NATIVE_QUALIFICATION
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Opt-in real PostgreSQL upgrade and projection, never the operational database.</summary>
    public sealed class ScopedGroupMembershipNativeTests(ITestOutputHelper output)
    {
        [Fact]
        public async Task SharedGroupHasIndependentResourceAssignmentsAndPreservesLegacyMemberships()
        {
            var token = TestContext.Current.CancellationToken;
            var maintenanceSettings = LocalMandateQualificationSettings.Load();
            var database = ServicePrincipalQualificationConnectionFactory.DatabasePrefix + Guid.NewGuid().ToString("N");
            await using var maintenance = new NpgsqlConnection(maintenanceSettings.ConnectionString);
            await maintenance.OpenAsync(token);
            await using (var verify = new NpgsqlCommand("""
                SELECT current_database()='postgres'
                    AND inet_server_addr() IN ('127.0.0.1'::inet,'::1'::inet)
                    AND inet_server_port()=@port AND current_user::text=@username
                    AND COALESCE((SELECT rolcreatedb OR rolsuper FROM pg_catalog.pg_roles WHERE rolname=current_user),FALSE);
                """, maintenance))
            {
                verify.Parameters.AddWithValue("port", maintenanceSettings.Port);
                verify.Parameters.AddWithValue("username", maintenanceSettings.Username!);
                Assert.True(await verify.ExecuteScalarAsync(token) is true);
            }
            await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\" WITH TEMPLATE template0;", maintenance))
                await create.ExecuteNonQueryAsync(token);
            output.WriteLine("Isolated scoped membership database: " + database);
            try
            {
                var settings = new NpgsqlConnectionStringBuilder(maintenanceSettings.ConnectionString) { Database=database };
                var factory = new ServicePrincipalQualificationConnectionFactory(settings.ConnectionString, database);
                await Qualify(factory, token);
            }
            finally
            {
                // Only the generated scratch database, never the configured operational name.
                await using var drop = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE);", maintenance);
                await drop.ExecuteNonQueryAsync(CancellationToken.None);
            }
            output.WriteLine("SCOPED GROUP MEMBERSHIP NATIVE QUALIFICATION - GREEN");
        }

        private async Task Qualify(ServicePrincipalQualificationConnectionFactory factory, CancellationToken token)
        {
            var app = new ApplicationKey("scoped-membership-fixture");
            var scope = Guid.NewGuid();
            var tenant = new TenantReference(scope, Guid.NewGuid());
            var foreignTenant = new TenantReference(scope, Guid.NewGuid());
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(app, scope),
                ServicePrincipalQualificationConnectionFactory.Destination, new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
            var group = new GroupReference(tenant, app, Guid.NewGuid());
            var legacy = new GroupReference(tenant, app, Guid.NewGuid());
            var a = new ResourceScopeReference(tenant, app, Guid.NewGuid());
            var b = new ResourceScopeReference(tenant, app, Guid.NewGuid());
            var c = new ResourceScopeReference(tenant, app, Guid.NewGuid());
            var child = new ResourceScopeReference(tenant, app, Guid.NewGuid());
            var foreign = new ResourceScopeReference(foreignTenant, app, Guid.NewGuid());
            var userA = new SubjectReference(scope, Guid.NewGuid());
            var userB = new SubjectReference(scope, Guid.NewGuid());
            var userLegacy = new SubjectReference(scope, Guid.NewGuid());
            var userForeign = new SubjectReference(scope, Guid.NewGuid());
            var memberA = Guid.NewGuid();
            var memberB = Guid.NewGuid();
            var memberLegacy = Guid.NewGuid();
            var memberForeign = Guid.NewGuid();
            var policy = Guid.NewGuid();
            var writePolicy = Guid.NewGuid();

            var migrator = new PostgreSqlSchemaMigrator(factory);
            await migrator.MigrateWithStagedStandingMandatesAsync(route, token);
            await using var native = await factory.OpenNativeAsync(route, token);
            await using (var seed = new NpgsqlCommand("""
                INSERT INTO identity_access.users(identity_scope_id,user_id,display_name,status)
                VALUES (@scope,@user_a,'A',1),(@scope,@user_b,'B',1),(@scope,@legacy_user,'Legacy',1),(@scope,@foreign_user,'Foreign',1);
                INSERT INTO identity_access.tenants(identity_scope_id,tenant_id,display_name,status)
                VALUES (@scope,@tenant,'Tenant',1),(@scope,@other_tenant,'Other tenant',1);
                INSERT INTO identity_access.tenant_memberships(identity_scope_id,membership_id,tenant_id,user_id,status)
                VALUES (@scope,@member_a,@tenant,@user_a,1),(@scope,@member_b,@tenant,@user_b,1),
                    (@scope,@legacy_member,@tenant,@legacy_user,1),(@scope,@foreign_member,@other_tenant,@foreign_user,1);
                INSERT INTO identity_access.application_security_models(identity_scope_id,application_key,model_version)
                VALUES (@scope,@app,1),(@scope,@app,2);
                INSERT INTO identity_access.application_capabilities(identity_scope_id,application_key,model_version,
                    capability_resource,capability_feature,capability_action,display_name)
                VALUES (@scope,@app,1,'data','record','read','Read'),(@scope,@app,1,'data','record','write','Write');
                INSERT INTO identity_access.application_scope_types(identity_scope_id,application_key,model_version,scope_type_key,
                    display_name,parent_scope_type_key,can_attach_to_tenant)
                VALUES (@scope,@app,1,'business','Business',NULL,TRUE),
                    (@scope,@app,1,'child','Child','business',FALSE),(@scope,@app,2,'business','Business',NULL,TRUE);
                INSERT INTO identity_access.resource_scopes(identity_scope_id,tenant_id,application_key,resource_scope_id,
                    scope_model_version,scope_type_key,external_resource_id,display_name,status)
                VALUES (@scope,@tenant,@app,@a,1,'business','a','A',1),(@scope,@tenant,@app,@b,1,'business','b','B',1),
                    (@scope,@tenant,@app,@c,1,'business','c','C',1),(@scope,@other_tenant,@app,@foreign,1,'business','foreign','Foreign',1);
                INSERT INTO identity_access.resource_scopes(identity_scope_id,tenant_id,application_key,resource_scope_id,
                    scope_model_version,scope_type_key,external_resource_id,display_name,parent_resource_scope_id,status)
                VALUES (@scope,@tenant,@app,@child,1,'child','child','Child',@a,1);
                INSERT INTO identity_access.user_groups(identity_scope_id,tenant_id,application_key,group_id,display_name,status)
                VALUES (@scope,@tenant,@app,@group,'Shared role',1),(@scope,@tenant,@app,@legacy,'Legacy role',1);
                INSERT INTO identity_access.managed_policies(identity_scope_id,application_key,policy_id,policy_key,display_name,status)
                VALUES (@scope,@app,@policy,'reader','Reader',1),(@scope,@app,@write_policy,'writer','Writer',1);
                INSERT INTO identity_access.managed_policy_versions(identity_scope_id,application_key,policy_id,policy_version,model_version)
                VALUES (@scope,@app,@policy,1,1),(@scope,@app,@write_policy,1,1);
                INSERT INTO identity_access.managed_policy_statements(identity_scope_id,application_key,policy_id,policy_version,
                    model_version,statement_id,capability_resource,capability_feature,capability_action)
                VALUES (@scope,@app,@policy,1,1,@read_statement,'data','record','read'),
                    (@scope,@app,@write_policy,1,1,@write_statement,'data','record','write');
                UPDATE identity_access.managed_policy_versions SET published_at=transaction_timestamp()
                WHERE identity_scope_id=@scope AND application_key=@app;
                INSERT INTO identity_access.managed_group_policy_bindings(identity_scope_id,tenant_id,application_key,group_id,
                    policy_id,policy_version,resource_scope_id,include_descendants)
                VALUES (@scope,@tenant,@app,@group,@policy,1,NULL,FALSE),
                    (@scope,@tenant,@app,@group,@write_policy,1,@b,FALSE),
                    (@scope,@tenant,@app,@legacy,@policy,1,@a,TRUE);
                INSERT INTO identity_access.group_memberships(identity_scope_id,tenant_id,application_key,group_id,tenant_membership_id)
                VALUES (@scope,@tenant,@app,@legacy,@legacy_member);
                """, native))
            {
                foreach (var (name, value) in new (string, object)[] {
                    ("scope",scope),("app",app.Value),("tenant",tenant.TenantId),("other_tenant",foreignTenant.TenantId),
                    ("user_a",userA.UserId),("user_b",userB.UserId),("legacy_user",userLegacy.UserId),("foreign_user",userForeign.UserId),
                    ("member_a",memberA),("member_b",memberB),("legacy_member",memberLegacy),("foreign_member",memberForeign),
                    ("a",a.ResourceScopeId),("b",b.ResourceScopeId),("c",c.ResourceScopeId),("child",child.ResourceScopeId),("foreign",foreign.ResourceScopeId),
                    ("group",group.GroupId),("legacy",legacy.GroupId),("policy",policy),("write_policy",writePolicy),
                    ("read_statement",Guid.NewGuid()),("write_statement",Guid.NewGuid()) })
                    seed.Parameters.AddWithValue(name,value);
                await seed.ExecuteNonQueryAsync(token);
            }
            const string historySql = """
                SELECT COALESCE(jsonb_agg(to_jsonb(m) ORDER BY version),'[]'::jsonb)::text
                FROM identity_access.schema_migrations m WHERE version<=37;
                """;
            const string legacySql = """
                SELECT COALESCE(jsonb_agg(to_jsonb(m) - 'membership_scope_mode' ORDER BY group_id,tenant_membership_id),'[]'::jsonb)::text
                FROM identity_access.group_memberships m;
                """;
            var history = await Scalar(native,historySql,token);
            var oldEdges = await Scalar(native,legacySql,token);
            await migrator.MigrateAsync(route, token);
            await migrator.MigrateAsync(route, token);
            Assert.Equal(history, await Scalar(native,historySql,token));
            Assert.Equal(oldEdges, await Scalar(native,legacySql,token));
            Assert.Equal(38L, (long)(await Scalar(native,"SELECT count(*) FROM identity_access.schema_migrations;",token))!);
            Assert.Equal(0L, (long)(await Scalar(native,"SELECT count(*) FROM identity_access.scoped_group_memberships;",token))!);
            output.WriteLine("PASS: 0037 -> 0038 and repeat upgrade, old migration checksums and legacy membership preserved");

            var store = new PostgreSqlScopedGroupMembershipStore(factory);
            var reader = new PostgreSqlAssignedCapabilityReader(factory);
            Task<IReadOnlyList<AssignedCapabilityGrant>> Grants(SubjectReference subject, ResourceScopeReference? resource)
                => reader.ListAsync(route,tenant,subject,app,resource,token);
            Assert.Single(await Grants(userLegacy,a));
            Assert.Single(await Grants(userLegacy,child));
            Assert.Empty(await Grants(userLegacy,b));
            Assert.Empty(await Grants(userLegacy,null));
            Assert.False(await store.EnableScopedModeAsync(route,legacy,1,token));
            Assert.True(await store.EnableScopedModeAsync(route,group,1,token));
            Assert.False(await store.EnableScopedModeAsync(route,group,2,token));
            Assert.Equal(group.GroupId,Assert.Single(await store.ListGroupsAsync(route,tenant,app,0,50,token)).GroupId);
            var legacyStore = new PostgreSqlGroupMembershipMutationStore(factory);
            Assert.Null(await legacyStore.AddIfActiveAsync(route,group,memberA,token));
            // Even bypassing the old mutation store, the new composite foreign key rejects legacy edges.
            var fk = await Assert.ThrowsAsync<PostgresException>(() => Execute(native,"""
                INSERT INTO identity_access.group_memberships(identity_scope_id,tenant_id,application_key,group_id,tenant_membership_id)
                VALUES (@scope,@tenant,@app,@group,@member);
                """,token,("scope",scope),("tenant",tenant.TenantId),("app",app.Value),("group",group.GroupId),("member",memberA)));
            Assert.Equal("23503",fk.SqlState);
            Assert.Empty(await Grants(userA,a));
            Assert.Empty(await Grants(userA,null));
            Assert.False(await store.AddAsync(route,group,memberA,a,1,1,1,token));
            Assert.False(await store.AddAsync(route,group,memberA,a,2,1,2,token));
            Assert.False(await store.AddAsync(route,group,memberForeign,a,2,1,1,token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.AddAsync(route,group,memberA,foreign,2,1,1,token));

            Assert.True(await store.AddAsync(route,group,memberA,a,2,1,1,token));
            Assert.True(await store.AddAsync(route,group,memberB,b,2,1,1,token));
            Assert.False(await store.AddAsync(route,group,memberA,a,2,1,1,token));
            var ga=Assert.Single(await Grants(userA,a));
            Assert.Equal(group,ga.Group);
            Assert.Equal(a,ga.TargetScope);
            Assert.False(ga.IncludeDescendants);
            Assert.Equal(2,(await Grants(userB,b)).Count);
            Assert.All(await Grants(userB,b),grant=>{Assert.Equal(group,grant.Group);Assert.Equal(b,grant.TargetScope);Assert.False(grant.IncludeDescendants);});
            Assert.Empty(await Grants(userA,b));
            Assert.Empty(await Grants(userA,c));
            Assert.Empty(await Grants(userA,child));
            Assert.Empty(await Grants(userA,null));
            Assert.Empty(await Grants(userB,a));
            Assert.Empty(await Grants(userB,null));
            Assert.Equal(memberA,Assert.Single(await store.ListAsync(route,a,0,50,token)).TenantMembershipId);
            Assert.Equal(memberB,Assert.Single(await store.ListAsync(route,b,0,50,token)).TenantMembershipId);
            Assert.Empty(await store.ListAsync(route,c,0,50,token));
            output.WriteLine("PASS: same Group ID, independent A/B users, C/child/tenant/foreign refusal");

            Assert.True(await store.AddAsync(route,group,memberA,c,2,1,1,token));
            Assert.Single(await Grants(userA,c));
            Assert.True(await store.RemoveAsync(route,group,memberA,c,token));
            Assert.False(await store.RemoveAsync(route,group,memberA,c,token));
            Assert.Empty(await Grants(userA,c));
            Assert.Single(await Grants(userA,a));
            Assert.Equal(2,(await Grants(userB,b)).Count);
            await Execute(native,"UPDATE identity_access.resource_scopes SET status=2,row_version=row_version+1 WHERE identity_scope_id=@scope AND tenant_id=@tenant AND application_key=@app AND resource_scope_id=@id;",
                token,("scope",scope),("tenant",tenant.TenantId),("app",app.Value),("id",a.ResourceScopeId));
            Assert.Empty(await Grants(userA,a));
            await Execute(native,"UPDATE identity_access.resource_scopes SET scope_model_version=2,row_version=row_version+1 WHERE identity_scope_id=@scope AND tenant_id=@tenant AND application_key=@app AND resource_scope_id=@id;",
                token,("scope",scope),("tenant",tenant.TenantId),("app",app.Value),("id",b.ResourceScopeId));
            Assert.Empty(await Grants(userB,b));
            Assert.Equal(1,Assert.Single(await store.ListAsync(route,b,0,50,token)).ScopeModelVersion);
            Assert.Equal(oldEdges,await Scalar(native,legacySql,token));
            Assert.Equal(4L,(long)(await Scalar(native,"SELECT count(*) FROM identity_access.security_mutation_events WHERE table_name='scoped_group_memberships';",token))!);
            output.WriteLine("PASS: exact revocation, no duplicate audit, disabled scope, changed model pin and legacy readback");
        }

        private static async Task<object?> Scalar(NpgsqlConnection connection,string sql,CancellationToken token)
        {
            await using var command = new NpgsqlCommand(sql,connection);
            return await command.ExecuteScalarAsync(token);
        }
        private static async Task Execute(NpgsqlConnection connection,string sql,CancellationToken token,params (string Name,object Value)[] values)
        {
            await using var command = new NpgsqlCommand(sql,connection);
            foreach (var (name,value) in values) command.Parameters.AddWithValue(name,value);
            await command.ExecuteNonQueryAsync(token);
        }
    }
}
#endif
