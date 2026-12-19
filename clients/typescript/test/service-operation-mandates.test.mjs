import test from "node:test";
import assert from "node:assert/strict";
import { IdentityAccessClient } from "../dist/index.js";

const id=n=>"42111111-1111-4111-8111-"+String(n).padStart(12,"0");
const context={identityScopeId:id(1),applicationKey:"example-app",credential:{
  kind:"session",clientId:"admin-web",sessionId:id(2),sessionToken:"opaque-session-token"}};
const template={mandateId:id(3),mandateVersion:1,identityScopeId:id(1),applicationKey:"example-app",servicePrincipalId:id(4),
  clientId:"svc-"+id(5).replaceAll("-",""),operationKey:"reviewed-operation",modelVersion:1,
  manifestSha256:"a".repeat(64),tenantId:id(6),resourceScopeId:id(7),scopeType:"business",
  externalResourceId:"example-business",notBefore:"2026-01-01T00:00:00Z",expiresAt:null};
const head={...template,revision:1,eventKind:"imported",recordedAt:"2026-01-01T00:00:01Z"};
const json=(value,status=200)=>new Response(JSON.stringify(value),{status,headers:{"content-type":"application/json"}});
const client=fetch=>new IdentityAccessClient({baseUrl:"https://identity.example.test",fetch}).serviceIdentity;
test("generic mandate list uses human session and exact application/principal boundary",async()=>{
  const api=client(async (input,init)=>{
    const u=new URL(input);
    assert.equal(u.pathname,"/api/v1/identity-scopes/"+id(1)+"/applications/example-app/service-identity/mandates");
    assert.equal(u.searchParams.get("principalId"),id(4));assert.equal(u.searchParams.get("limit"),"50");
    assert.equal(new Headers(init.headers).get("Authorization"),"IdentitySession opaque-session-token");
    return json([{template,head},{template:{...template,mandateId:id(8),expiresAt:"2026-02-01T00:00:00Z"},head:null}]);
  });
  const rows=await api.listMandates(context,id(4));
  assert.equal(rows.length,2);assert.equal(rows[0].head.expiresAt,null);assert.equal(rows[1].head,null);
});
test("foreign application, wrong principal, mismatched head, malformed standing metadata and duplicate entries are refused",async()=>{
  for(const value of [
    [{template:{...template,applicationKey:"another-app"},head:null}],
    [{template:{...template,servicePrincipalId:id(99)},head:null}],
    [{template,head:{...head,resourceScopeId:id(99)}}],
    [{template,head:{...head,eventKind:"activated"}}],
    [{template,head:{...head,expiresAt:undefined}}],
    [{template,head},{template,head}],
  ])await assert.rejects(client(async()=>json(value)).listMandates(context,id(4)));
});
test("registry mutations use expected head versions and validate readback; no caller-provided operation or scope",async()=>{
  const api=client(async (input,init)=>{
    const u=new URL(input),body=JSON.parse(init.body);
    if(u.pathname.endsWith("/import")){assert.deepEqual(body,{expectedVersion:1});return json(head,201);}
    assert.ok(u.pathname.endsWith("/revoke"));assert.deepEqual(body,{expectedVersion:1,expectedRevision:1});
    return json({...head,eventKind:"revoked",revision:2});
  });
  assert.equal((await api.importMandate(context,template.mandateId,1)).eventKind,"imported");
  assert.equal((await api.revokeMandate(context,template.mandateId,1,1)).eventKind,"revoked");
  await assert.rejects(client(async()=>json(head)).revokeMandate(context,template.mandateId,1,1));
});
test("renewal sends explicit validity and verifies the new version and expiry",async()=>{
  const end="2030-01-31T15:30:00.000Z";
  for(const choice of [{validity:"limited",expiresAt:end},{validity:"permanent"}]){
    const api=client(async(input,init)=>{
      assert.ok(new URL(input).pathname.endsWith("/renew"));
      assert.deepEqual(JSON.parse(init.body),{expectedVersion:1,expectedRevision:1,...choice});
      return json({...head,revision:2,mandateVersion:2,eventKind:"activated",expiresAt:choice.expiresAt??null});
    });
    await api.successorMandate(context,template.mandateId,1,1,choice);
    await assert.rejects(client(async()=>json(head)).successorMandate(context,template.mandateId,1,1,choice));
  }
  for(const bad of [1441,{validity:"permanent",expiresAt:end},{validity:"limited"}])
    assert.throws(()=>client(async()=>json(head)).successorMandate(context,template.mandateId,1,1,bad));
});
