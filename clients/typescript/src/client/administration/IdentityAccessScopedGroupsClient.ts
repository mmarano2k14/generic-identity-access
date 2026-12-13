import type { IdentityAdministrationContext, IdentityTenantAdministrationContext, IdentityScopedGroupRecord, IdentityScopedGroupMembershipRecord, IdentityAddScopedGroupMembershipRequest, IdentityScopedGroupListOptions } from "../../admin-contracts.js";
import { IdentityAccessClientError } from "../../errors.js";
import { IdentityAccessPathBuilder } from "../IdentityAccessPathBuilder.js";
import { IdentityAccessValueCodec as Value } from "../IdentityAccessValueCodec.js";
import { IdentityAccessAdministrationTransport } from "./IdentityAccessAdministrationTransport.js";

/** Native exact resource assignments. No tenant-wide membership fallback. */
export class IdentityAccessScopedGroupsClient {
  readonly #admin: IdentityAccessAdministrationTransport;
  public constructor(admin: IdentityAccessAdministrationTransport) { this.#admin = admin; }

  public async list(context: IdentityTenantAdministrationContext, options?: IdentityScopedGroupListOptions, signal?: AbortSignal): Promise<readonly IdentityScopedGroupRecord[]> {
    const path = `${IdentityAccessPathBuilder.tenantApplicationPath(context)}/scoped-groups${this.page(options)}`;
    return this.#admin.get(path, context, value => {
      const rows=Value.array(value, entry => {
        const row=Value.object(entry);
        return {groupId:this.id(Value.text(row.groupId)),displayName:Value.text(row.displayName),version:Value.positiveInteger(row.version)};
      });
      if(rows.length>(options?.limit??50)||new Set(rows.map(r=>r.groupId)).size!==rows.length)throw new IdentityAccessClientError("protocol");
      return rows;
    }, signal);
  }

  public async enable(context: IdentityAdministrationContext, sourceTenantId: string, groupId: string, expectedVersion: number, signal?: AbortSignal): Promise<void> {
    const path = `${IdentityAccessPathBuilder.administrationBasePath(context)}/scoped-groups/${this.id(sourceTenantId)}/${this.id(groupId)}/enable`;
    return this.#admin.postNoContent(path, context, {expectedVersion:Value.version(expectedVersion)}, signal);
  }

  public async listMembers(context: IdentityTenantAdministrationContext, resourceScopeId: string, options?: IdentityScopedGroupListOptions, signal?: AbortSignal): Promise<readonly IdentityScopedGroupMembershipRecord[]> {
    const scope=this.id(resourceScopeId);
    const path=this.membersPath(context,scope)+this.page(options);
    return this.#admin.get(path,context,value=>{
      const rows=Value.array(value,entry=>{
        const row=Value.object(entry);
        const observed=this.id(Value.text(row.resourceScopeId));
        if(observed!==scope)throw new IdentityAccessClientError("protocol");
        return {groupId:this.id(Value.text(row.groupId)),tenantMembershipId:this.id(Value.text(row.tenantMembershipId)),
          userId:this.id(Value.text(row.userId)),resourceScopeId:observed,scopeModelVersion:Value.positiveInteger(row.scopeModelVersion)};
      });
      if(rows.length>(options?.limit??50)||new Set(rows.map(r=>r.groupId+"/"+r.tenantMembershipId)).size!==rows.length)throw new IdentityAccessClientError("protocol");
      return rows;
    },signal);
  }

  public async addMember(context: IdentityTenantAdministrationContext, resourceScopeId: string, groupId: string, tenantMembershipId: string, request: IdentityAddScopedGroupMembershipRequest, signal?: AbortSignal): Promise<void> {
    const path=this.membersPath(context,resourceScopeId)+`/${this.id(groupId)}/${this.id(tenantMembershipId)}`;
    const expectedScopeModelVersion=Value.version(request.expectedScopeModelVersion);
    if(expectedScopeModelVersion>2147483647)throw new IdentityAccessClientError("configuration");
    return this.#admin.postNoContent(path,context,{expectedGroupVersion:Value.version(request.expectedGroupVersion),
      expectedScopeVersion:Value.version(request.expectedScopeVersion),expectedScopeModelVersion},signal);
  }

  public async removeMember(context: IdentityTenantAdministrationContext, resourceScopeId: string, groupId: string, tenantMembershipId: string, signal?: AbortSignal): Promise<boolean> {
    const path=this.membersPath(context,resourceScopeId)+`/${this.id(groupId)}/${this.id(tenantMembershipId)}`;
    return this.#admin.delete(path,context,signal);
  }

  private membersPath(context:IdentityTenantAdministrationContext,resourceScopeId:string):string {
    return `${IdentityAccessPathBuilder.tenantApplicationPath(context)}/resource-scopes/${this.id(resourceScopeId)}/group-memberships`;
  }
  private page(options?:IdentityScopedGroupListOptions):string {
    return options?IdentityAccessPathBuilder.administrationListQuery({...(options.offset===undefined?{}:{offset:options.offset}),...(options.limit===undefined?{}:{limit:options.limit})}):"";
  }
  private id(value:string):string {
    const id=Value.uuid(value);
    if(id==="00000000-0000-0000-0000-000000000000")throw new IdentityAccessClientError("configuration");
    return id;
  }
}
