// Node 24. No server, external SDK installation, private configuration or network.
import {test} from "node:test";
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {registerHooks} from "node:module";

const source=readFileSync(new URL("../../src/IdentityAccess.Api/Security/ServiceOperationMandateHttpEndpoints.cs",import.meta.url),"utf8");

test("V1 source contract retains the fixed route and error vocabulary",()=>{
  assert.ok(source.includes('"/api/v1/service-identity/mandates/{mandateId:guid}/{version:int}/check"'));
  assert.match(source,/app\.MapPost\(Route,/);
  const errors=[...source.matchAll(/return Error\((\d+),\s*"([^"]+)"\)/g)].map(m=>m[1]+" "+m[2]);
  assert.deepEqual([...new Set(errors)].sort(),[
    "400 invalid_request","401 invalid_token","403 mandate_denied","503 temporarily_unavailable"
  ]);
});

test("V1 source projection preserves exact business coordinates and metadata fields",()=>{
  const block=source.match(/return Results\.Json\(new\s*\{([^{}]*SERVICE_OPERATION_CHECK_V1[^{}]*)\}\);/u)?.[1];
  assert.ok(block);
  const fields=block.split(",").map(s=>s.trim().split(/\s*=/)[0]).sort();
  assert.deepEqual(fields,("kind decision mandateId mandateVersion operationKey auditEventId identityScopeId "+
    "servicePrincipalId applicationKey clientId tokenId tenantId resourceScopeId scopeType externalResourceId "+
    "modelVersion checkedAt tokenExpiresAt mandateExpiresAt").split(" ").sort());
  assert.match(block,/tenantId\s*=\s*mandate\.Target\.Tenant\.TenantId\b/);
  assert.match(block,/resourceScopeId\s*=\s*mandate\.Target\.ResourceScopeId\b/);
  assert.match(block,/externalResourceId\s*=\s*mandate\.ExternalResourceId\b/);
  assert.match(block,/decision\s*=\s*"allowed"/);
});

test("existing TypeScript administration binding forwards context, version and revision unchanged",async()=>{
  const hooks=registerHooks({resolve(name,context,next){
    if(name==="@identity-access/client")return {shortCircuit:true,
      url:"data:text/javascript,export class IdentityAccessClient { constructor(){throw Error('offline')} }"};
    return next(name,context);
  }});
  try{
    const {bindServiceOperationMandateAdministration:bind}=await import("../../packages/auth/src/service-identity.ts");
    const calls=[],context=Object.freeze({fixture:true});
    const client=Object.fromEntries(["listMandates","importMandate","successorMandate","revokeMandate"]
      .map(key=>[key,(...args)=>calls.push([key,...args])]));
    const api=bind(client,context);
    api.list(null,0,20);
    api.import("m",5);
    api.successor("m",5,9,60);
    api.revoke("m",6,10);
    assert.deepEqual(calls,[["listMandates",context,null,{offset:0,limit:20}],["importMandate",context,"m",5],
      ["successorMandate",context,"m",5,9,60],["revokeMandate",context,"m",6,10]]);
    for(const call of calls)assert.equal(call[1],context);
  }finally{hooks.deregister();}
});
