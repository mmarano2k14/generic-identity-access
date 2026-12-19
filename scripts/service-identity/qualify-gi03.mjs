// Synthetic database only. No network, bind mount, profile, application host or secrets.
import assert from "node:assert/strict";
import {readFileSync,readdirSync} from "node:fs";
import {execFile} from "node:child_process";
import {fileURLToPath} from "node:url";
import {join} from "node:path";
import {randomUUID} from "node:crypto";

const root=fileURLToPath(new URL("../../",import.meta.url));
const read=p=>readFileSync(join(root,p),"utf8").replace(/^\uFEFF/,"");
const folder="src/IdentityAccess.Infrastructure.PostgreSql/Migrations";
const files=readdirSync(join(root,folder)).filter(f=>f.endsWith(".sql")).sort();
assert.deepEqual(files.map(f=>f.slice(0,4)),Array.from({length:39},(_,i)=>String(i+1).padStart(4,"0")));
assert.deepEqual(files.slice(-2),["0038_scoped_group_memberships.sql","0039_reviewed_mandate_renewal.sql"]);
const candidate=read("docs/service-identity/schema-candidates/0040_tenant_mandate_governance.sql");

async function exercise(sql,resolver=false,auditOnly=false){
  const id=()=>"'"+randomUUID()+"'";
  const scope=id(),tenant=id(),other=id(),client=id(),principal=id(),a=id(),b=id(),parent=id(),legacy=id();
  const model="repeat('a',64)";
  const prefix=[scope,"'fixture'",principal,client,tenant,1,model].join(",");
  const table="identity_access.service_governance_events";
  const heads="identity_access.service_governance_heads";
  const mutation="identity_access.security_mutation_events WHERE table_name='service_governance_events'";
  const key="'read-asset'";
  const start="'2026-01-01 00:00:00+00'";
  const exact=await sql(`CREATE SCHEMA identity_access;
    ${files.map(f=>"BEGIN;\n"+read(folder+"/"+f)+"\nCOMMIT;").join("\n")}
    SET search_path TO identity_access,pg_catalog;
    INSERT INTO tenants(identity_scope_id,tenant_id,display_name,status) VALUES
      (${scope},${tenant},'T1',1),(${scope},${other},'T2',1);
    INSERT INTO application_security_models VALUES (${scope},'fixture',1);
    INSERT INTO application_security_model_registrations VALUES (${scope},'fixture',1,1,'fixture',${model});
    INSERT INTO application_scope_types VALUES (${scope},'fixture',1,'business','Business',null,true);
    INSERT INTO resource_scopes VALUES
      (${scope},${tenant},'fixture',${a},1,'business','A','A',null,1),
      (${scope},${tenant},'fixture',${b},1,'business','B','B',null,1);
    INSERT INTO service_principals VALUES (${scope},${principal},'fixture','Fixture');
    UPDATE service_principals SET status=2,row_version=2;
    INSERT INTO service_client_registrations VALUES (${client},${scope},'fixture',${principal});
    UPDATE service_client_registrations SET status=2,row_version=2;
    INSERT INTO service_operation_mandate_events VALUES
      (${scope},'fixture',${legacy},1,1,'imported',${principal},${client},${key},1,${model},
       ${tenant},${a},'business','A',${start},NULL);
    SELECT to_jsonb(h)::text FROM service_operation_mandate_heads h;`);
  assert.equal(JSON.parse(exact).external_resource_id,"A");
  await sql("BEGIN;\n"+candidate+"\nROLLBACK;");
  assert.equal(await sql("SELECT (to_regclass('identity_access.service_governance_events') IS NULL)::int;"),"1");
  await sql("BEGIN;\n"+candidate+"\nCOMMIT;");
  const event=(kind,op,resource,revision,action,details="NULL,NULL,NULL,NULL")=>
    `INSERT INTO ${table} VALUES (${id()},${prefix},'${kind}',${op},${resource},${revision},'${action}',${details});`;
  const target=(r,name,ver=1)=>`${r},${ver},'business','${name}'`;
  const A=target(a,"A"),B=target(b,"B"),none="NULL,NULL,NULL,NULL";
  const issue=(rev,act,mid=parent,version=1,from=start,until="NULL")=>
    event("parent",key,none,rev,act,[mid,version,from,until].join(","));
  const member=(resource,n,action)=>event("membership",null,resource,n,action);
  const op=(resource,n,action)=>event("operation",key,resource,n,action);
  if(auditOnly){
    const {qualifyAudit}=await import("./qualify-mandate-audit.mjs");
    const audit=await qualifyAudit({sql,read,id,scope,principal,client,tenant,other,a,b,parent,legacy,key,issue,member,op,A,B});
    const {governance}=await import("./qualify-mandate-governance.mjs");
    return audit+"\n"+await governance({read,sql,id,scope,tenant,client,principal,a,b});
  }
  if(resolver){
    const {probes}=await import("./service-mandate-resolution/probes.mjs");
    return probes({read,sql,scope,principal,client,tenant,other,a,b,legacy,parent,key,model,
      issue,member,op,event,A,B,start,id});
  }
  let refusals=0;
  const refuse=async(statement,...codes)=>{
    await assert.rejects(sql(statement),e=>codes.includes(e.code));refusals++;
  };
  await sql(issue(1,"issue")+member(A,1,"enroll")+member(B,1,"enroll")+op(A,1,"direct")+op(B,1,"inherit"));
  await refuse(issue(2,"renew",parent,2),"23514");
  await refuse(issue(2,"issue",id()),"23514");
  await refuse(member(A,3,"remove"),"23514");
  await refuse(member(A,1,"enroll").replace(tenant,other),"23514","23503");
  await refuse(op(target(b,"A"),2,"exclude"),"23514");
  await refuse(op(target(b,"B",2),2,"exclude"),"23514");
  await refuse(op(A,2,"inherit").replace(model,"repeat('b',64)"),"23514");
  await refuse(event("service",null,B,1,"clear"),"23514");
  await refuse("UPDATE "+table+" SET action=action;","55000");
  await refuse("DELETE FROM "+table+";","55000");
  await refuse("TRUNCATE "+table+";","55000");
  await sql("BEGIN;"+event("service",null,A,1,"exclude")+"ROLLBACK;");
  assert.equal(await sql("SELECT count(*) FROM "+mutation+";"),"5");
  // Two sessions contend for the same revision. Either writer may win.
  const race=await Promise.allSettled(["exclude","direct"].map(action=>
    sql("BEGIN;"+op(B,2,action)+"DO $$ BEGIN PERFORM pg_sleep(0.2); END $$;COMMIT;")));
  assert.equal(race.filter(x=>x.status==="fulfilled").length,1);
  assert.ok(["23505","23514"].includes(race.find(x=>x.status==="rejected").reason.code));
  await sql(event("service",null,B,1,"exclude")+member(B,2,"remove")+issue(2,"revoke"));
  await refuse(issue(3,"issue"),"23505");
  await refuse(issue(3,"renew",parent,2),"23514");
  const current=async(kind,resource)=>sql(`SELECT action FROM ${heads} WHERE stream_kind='${kind}' AND resource_scope_id IS NOT DISTINCT FROM ${resource}::uuid;`);
  assert.equal(await current("parent",null),"revoke");
  assert.equal(await current("membership",b),"remove");
  assert.equal(await current("membership",a),"enroll");
  assert.equal(await current("operation",a),"direct");
  assert.equal(await current("service",b),"exclude");
  assert.equal(await sql("SELECT count(*) FROM "+table+";"),"9");
  assert.equal(await sql("SELECT count(*) FROM "+mutation+";"),"9");
  assert.equal(await sql("SELECT to_jsonb(h)::text FROM identity_access.service_operation_mandate_heads h;"),exact);
  const temporary=id();
  const issueTemporary=issue(3,"issue",temporary,1,start,"'2026-01-01 01:00:00+00'");
  await sql(issueTemporary);
  await refuse(issue(4,"renew",temporary,2,"now()", "NULL"),"23514");
  await refuse(issue(4,"renew",temporary,2,"now()", "now()+interval '25 hours'"),"23514");
  await sql(issue(4,"renew",temporary,2,"now()", "now()+interval '1 hour'"));
  await refuse(issue(5,"renew",temporary,3,"now()", "now()+interval '2 hours'"),"23514");
  assert.equal(await current("parent",null),"renew");
  assert.equal(await sql("SELECT count(*) FROM "+table+";"),"11");
  assert.equal(await sql("SELECT count(*) FROM "+mutation+";"),"11");
  return "GI03_STORAGE_GREEN MIGRATIONS=39 CANDIDATE=0040 V1_UNCHANGED DDL_ROLLBACK EVENTS=11 AUDIT=11 REFUSED="+refusals+" RACE_WINNERS=1";
}

function docker(args,input=""){
  return new Promise((resolve,reject)=>{
    const child=execFile("docker",args,{windowsHide:true,timeout:180000,maxBuffer:8388608},(error,out,err)=>{
      if(error){
        const state=err.match(/ERROR:\s+([0-9A-Z]{5}):/u)?.[1];
        if(state)error.code=state;
        reject(error);
      }else resolve(out.trim());
    });
    child.stdin.on("error",e=>{if(e.code!=="EPIPE")reject(e);});
    child.stdin.end(input);
  });
}
const resolver=process.argv[3]==="--resolver";
const auditOnly=process.argv[3]==="--audit";
assert.deepEqual(process.argv.slice(2),auditOnly?["--docker","--audit"]:resolver?["--docker","--resolver"]:["--docker"]);
const container=await docker(["run","--rm","--network","none","-d","--user","postgres","--entrypoint","sleep","postgres:17-alpine","600"]);
assert.match(container,/^[0-9a-f]{64}$/);
let result;
try{
  await docker(["exec",container,"sh","-ec",`initdb -D /tmp/gi03 -U postgres --locale=C -E UTF8 --auth-local=trust --auth-host=reject
    pg_ctl -D /tmp/gi03 -l /tmp/gi03.log -o "-h '' -k /tmp" -w start`]);
  result=await exercise(input=>docker(["exec","-i",container,"psql","-X","-qAt","-v","ON_ERROR_STOP=1","-v","VERBOSITY=verbose","-h","/tmp","-U","postgres","-d","postgres"],input),resolver,auditOnly);
}finally{
  await docker(["rm","-f","-v",container]);
}
console.log(resolver?(await import("./service-mandate-resolution/probes.mjs")).verify(root,result):result);
