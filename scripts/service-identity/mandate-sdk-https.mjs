import {hooks} from "./mandate-sdk-source.mjs";
import {request} from "node:https";
import {X509Certificate} from "node:crypto";
import assert from "node:assert/strict";

let stage="input";
try {
  const {IdentityAccessClient}=await import("../../clients/typescript/src/index.ts");
  let input="";
  for await(const chunk of process.stdin) input+=chunk;
  const {address,certificate,assertion,exact,inherited,revoked,unregistered}=JSON.parse(input);
  const origin=new URL(address);
  assert.equal(origin.hostname,"127.0.0.1");
  assert.equal(origin.protocol,"https:");
  assert.ok(Number(origin.port)>1023);
  const ca=new X509Certificate(certificate);
  assert.equal(ca.checkIP(origin.hostname),origin.hostname);
  const statuses=[];
  const fetch=(url,init)=>new Promise((resolve,reject)=>{
    assert.equal(new URL(url).origin,origin.origin);
    assert.equal(init.method,"POST");
    assert.equal(init.redirect,"error");
    const req=request(url,{agent:false,ca:certificate,rejectUnauthorized:true,
      method:init.method,headers:init.headers,signal:init.signal},res=>{
      statuses.push(res.statusCode);
      let body="";
      res.setEncoding("utf8");
      res.on("data",chunk=>{body+=chunk;});
      res.once("error",reject);
      res.once("end",()=>resolve(new Response(body,{status:res.statusCode,headers:res.headers})));
    });
    req.once("error",reject);
    req.end(init.body);
  });
  const api=new IdentityAccessClient({baseUrl:origin.origin,fetch}).serviceIdentity;
  stage="issue";
  const token=await api.issue(exact.clientId,assertion);
  stage="direct";
  const direct=await api.checkEffectiveMandate(token,exact);
  stage="inherited";
  const tenant=await api.checkEffectiveMandate(token,inherited);
  assert.notEqual(direct.auditEventId,tenant.auditEventId);
  for(const [name,target] of Object.entries({revoked,unregistered})){
    stage=name;
    await assert.rejects(api.checkEffectiveMandate(token,target),e=>e.httpStatus===403);
  }
  stage="transport";
  assert.deepEqual(statuses,[200,200,200,403,403]);
  process.stdout.write(JSON.stringify({token:token.tokenId,ids:[direct.auditEventId,tenant.auditEventId]}));
} catch {
  console.error("SDK_HTTPS_FAILED stage="+stage);
  process.exitCode=1;
} finally {hooks.deregister();}
