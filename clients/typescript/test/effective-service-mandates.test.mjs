import test from "node:test";
import assert from "node:assert/strict";
import {IdentityAccessClient,IdentityAccessClientError} from "../dist/index.js";

const id=n=>"42111111-1111-4111-8111-"+String(n).padStart(12,"0");
const date=ms=>new Date(Date.now()+ms).toISOString();
const baseUrl="https://fixture.example.test";
const make=fetch=>new IdentityAccessClient({baseUrl,fetch}).serviceIdentity;
const json=(v,status=200)=>new Response(JSON.stringify(v),{status,headers:{"content-type":"application/json"}});
const compact=id(1).replaceAll("-","");
const issued={tokenId:id(2),accessToken:"sat1_"+compact+"."+"a".repeat(43),tokenType:"Bearer",expiresAt:date(90000),expiresIn:90};
const exact={mandateId:id(3),mandateVersion:2,servicePrincipalId:id(4),clientId:"svc-"+compact,
  identityScopeId:id(5),applicationKey:"fixture",tenantId:id(6),operationKey:"read-asset",modelVersion:1,
  resourceScopeId:id(7),scopeType:"business",externalResourceId:"site-a"};
const effective={...exact,policyId:id(8),source:"Tenant",manifestSha256:"a".repeat(64),resourceVersion:1};
const proof=()=>({...exact,kind:"SERVICE_OPERATION_CHECK_V1",decision:"allowed",auditEventId:id(9),tokenId:issued.tokenId,
  checkedAt:date(0),tokenExpiresAt:issued.expiresAt,mandateExpiresAt:null});
const current=()=>({...proof(),...effective,kind:"SERVICE_OPERATION_CHECK_V2",parentRevision:2,membershipRevision:1,
  serviceRevision:null,operationRevision:3,directRevision:null});

test("explicit V1, V2 inherited and V2 direct checks use bodyless authenticated requests",async()=>{
  const calls=[],results=[proof(),current(),{...current(),source:"Exact",directRevision:1,parentRevision:null,membershipRevision:null}];
  const api=make(async(url,init)=>{calls.push([new URL(url).pathname,init]);return json(results[calls.length-1]);});
  assert.deepEqual(await api.checkExactMandate(issued,exact),results[0]);
  assert.deepEqual(await api.checkEffectiveMandate(issued,effective),results[1]);
  assert.deepEqual(await api.checkEffectiveMandate(issued,{...effective,source:"Exact"}),results[2]);
  assert.equal(calls[0][0],"/api/v1/service-identity/mandates/"+id(3)+"/2/check");
  for(const [path] of calls.slice(1))assert.equal(path,"/api/v2/service-identity/policies/"+id(8)+"/resources/"+id(7)+"/check");
  for(const [,init] of calls){
    assert.equal(init.method,"POST");assert.equal(init.body,undefined);
    assert.equal(init.redirect,"error");assert.equal(init.credentials,"omit");assert.equal(init.cache,"no-store");
    assert.equal(init.headers.Authorization,"Bearer "+issued.accessToken);
  }
});
test("versions cannot be substituted and a V2 expectation cannot enter V1",async()=>{
  let calls=0;
  const api=make(async()=>json(++calls===1?proof():current()));
  await assert.rejects(api.checkEffectiveMandate(issued,effective));
  await assert.rejects(api.checkExactMandate(issued,exact));
  await assert.rejects(api.checkExactMandate(issued,effective));
  assert.equal(calls,2);
});
test("foreign or stale proofs, mixed provenance and unexpected fields are refused",async()=>{
  const bad={kind:"SERVICE_OPERATION_CHECK_V1",source:"Exact",decision:"denied",policyId:id(55),mandateId:id(55),
    mandateVersion:3,servicePrincipalId:id(55),clientId:"svc-"+"b".repeat(32),tenantId:id(55),identityScopeId:id(55),
    applicationKey:"other",operationKey:"publish",modelVersion:9,manifestSha256:"b".repeat(64),resourceVersion:2,
    resourceScopeId:id(55),scopeType:"other",externalResourceId:"site-b",parentRevision:null,membershipRevision:null,
    operationRevision:0,serviceRevision:2**53,directRevision:1,auditEventId:"bad",tokenId:id(55),checkedAt:date(-30000),
    tokenExpiresAt:date(40000),mandateExpiresAt:date(-1000),extra:"forbidden"};
  for(const [k,v] of Object.entries(bad)){
    const api=make(async()=>json({...current(),[k]:v}));
    await assert.rejects(api.checkEffectiveMandate(issued,effective),IdentityAccessClientError,k);
  }
  for(const change of [{checkedAt:date(30000)},{checkedAt:"2026-02-30"},{directRevision:undefined},
    {source:"Exact",directRevision:null},{parentRevision:0}]){
    await assert.rejects(make(async()=>json({...current(),...change})).checkEffectiveMandate(issued,effective));
  }
});
test("HTTP failures never retry, downgrade or expose a bearer",async()=>{
  for(const status of [401,403,404,409,503]){
    let calls=0;
    const api=make(async()=>{calls++;return json({message:issued.accessToken},status);});
    await assert.rejects(api.checkEffectiveMandate(issued,effective),e=>e.httpStatus===status&&!String(e).includes(issued.accessToken));
    assert.equal(calls,1);
  }
});
test("insecure transport, expired credentials and mismatched clients fail before dispatch",async()=>{
  let calls=0;
  const fetch=async()=>{calls++;return json(current());};
  const insecure=new IdentityAccessClient({baseUrl:"http://127.0.0.1",fetch}).serviceIdentity;
  await assert.rejects(insecure.checkEffectiveMandate(issued,effective));
  await assert.rejects(make(fetch).checkEffectiveMandate({...issued,expiresAt:date(-1)},effective));
  await assert.rejects(make(fetch).checkEffectiveMandate(issued,{...effective,clientId:"svc-"+"b".repeat(32)}));
  assert.equal(calls,0);
});
test("request target cannot change while the check is in flight",async()=>{
  const target={...effective};
  const api=make(async()=>{target.tenantId=id(99);return json({...current(),tenantId:id(99)});});
  await assert.rejects(api.checkEffectiveMandate(issued,target));
});

const ctx={identityScopeId:id(5),applicationKey:"fixture",credential:{kind:"session",sessionId:id(90),
  clientId:"fixture-human",sessionToken:"fixture-human-token"}};
const plan={planId:id(10),tenant:id(6),principal:id(4),client:id(1),stream:"membership",action:"enroll"};
const impact={resource:id(7),operation:"read-asset",expectedRevision:0,before:"None",after:"Tenant",
  reason:"ParentSelected",serviceException:null,operationException:null,resourceVersion:1,parentId:id(3),
  parentVersion:2,starts:date(-60000),expires:null};
const review={...plan,digest:"A".repeat(64),resources:1,added:1,removed:0,impacts:[impact]};
const preview={approved:false,impact:"CANDIDATE_SELECTION_ONLY",executionAuthority:"NOT_GRANTED",review};
test("human preview and approval send only the reviewed digest",async()=>{
  const calls=[];
  const api=make(async(url,init)=>{calls.push([url,init]);return json({...preview,approved:calls.length===2});});
  const result=await api.previewMandatePlan(ctx,plan);
  assert.deepEqual(result,preview);
  assert.ok(Object.isFrozen(result.review.impacts[0]));
  assert.equal((await api.approveMandatePlan(ctx,result.review)).approved,true);
  const path=baseUrl+"/api/v1/identity-scopes/"+id(5)+"/applications/fixture/service-identity/mandate-plans/"+id(10);
  assert.equal(calls[0][0],path+"/preview");assert.equal(calls[0][1].body,undefined);
  assert.equal(calls[1][0],path+"/approve");assert.deepEqual(JSON.parse(calls[1][1].body),{expectedDigest:review.digest});
  for(const [,init] of calls)assert.match(init.headers.Authorization,/^IdentitySession /);
});
test("foreign plans, duplicate impacts, wrong counters and false authority are refused",async()=>{
  for(const diff of [{tenant:id(77)},{client:id(77)},{principal:id(77)},{planId:id(77)},{stream:"parent"},{action:"remove"},
    {impacts:[impact,impact]},{added:0},{removed:1},{resources:2},{digest:"bad"}]){
    await assert.rejects(make(async()=>json({...preview,review:{...review,...diff}})).previewMandatePlan(ctx,plan));
  }
  await assert.rejects(make(async()=>json({...preview,executionAuthority:"GRANTED"})).previewMandatePlan(ctx,plan));
});
test("approval rejects a stale digest, altered readback and conflicts without retry",async()=>{
  for(const diff of [{digest:"B".repeat(64)},{impacts:[{...impact,expectedRevision:1}]}]){
    await assert.rejects(make(async()=>json({...preview,approved:true,review:{...review,...diff}})).approveMandatePlan(ctx,review));
  }
  let calls=0;
  await assert.rejects(make(async()=>{calls++;return json({},409);}).approveMandatePlan(ctx,review),e=>e.httpStatus===409);
  assert.equal(calls,1);
});
test("machine credentials cannot enter either human plan operation",async()=>{
  let dispatched=0;
  const api=make(async()=>{dispatched++;return json(preview);});
  for(const credential of [{kind:"bearer",accessToken:issued.accessToken},{...ctx.credential,sessionToken:issued.accessToken}]){
    await assert.rejects(api.previewMandatePlan({...ctx,credential},plan));
    await assert.rejects(api.approveMandatePlan({...ctx,credential},review));
  }
  assert.equal(dispatched,0);
});
