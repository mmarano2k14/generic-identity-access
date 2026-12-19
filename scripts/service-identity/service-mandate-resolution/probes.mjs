import assert from "node:assert/strict";
import {execFileSync} from "node:child_process";
import {join} from "node:path";

export async function probes({read,sql,scope,principal,client,tenant,other,a,b,legacy,parent,key,model,
  issue,member,op,event,A,B,start,id}){
  const source=read("src/IdentityAccess.Infrastructure.PostgreSql/Directory/PostgreSqlServiceMandateResolver.cs");
  const query=source.match(/const string Query = """([\s\S]*?)""";/u)?.[1];
  assert.ok(query);
  const cases=[];
  const raw=s=>s.slice(1,-1);
  const expected={Scope:raw(scope),Application:"fixture",Principal:raw(principal),Client:raw(client),
    Tenant:raw(tenant),Resource:raw(b),Type:"business",External:"B",Operation:raw(key),Model:1,Manifest:"a".repeat(64)};
  async function check(name,reason="TargetMismatch",changes={},mandate=null,version=null){
    const x={...expected,...changes};
    const args=Object.values(x).map(v=>typeof v==="number"?v:"'"+v.replaceAll("'","''")+"'").join(",");
    const result=await sql(`PREPARE resolve_service_mandate(uuid,text,uuid,uuid,uuid,uuid,text,text,text,integer,text) AS ${query};
      EXECUTE resolve_service_mandate(${args});`);
    const row=result?JSON.parse(result):null;
    if(reason==="TargetMismatch")assert.equal(row,null,name);
    else {
      assert.deepEqual(row.Coordinate,x,name);
      assert.equal(row.Direct.length,x.External==="A"?1:0,name);
    }
    cases.push({Name:name,Expected:x,Row:result||null,Reason:reason,Path:mandate===legacy?"Exact":mandate?"Tenant":"None",
      Id:mandate?raw(mandate):null,Version:version});
    return row;
  }
  const first={Resource:raw(a),External:"A"};
  await check("legacy","ExactSelected",first,legacy,1);
  await check("other tenant","TargetMismatch",{Tenant:raw(other)});
  await check("external mismatch","TargetMismatch",{External:"A"});
  await check("wrong principal","TargetMismatch",{Principal:raw(id())});
  await check("wrong client","TargetMismatch",{Client:raw(id())});
  await check("wrong application","TargetMismatch",{Application:"unrelated"});
  await check("wrong identity scope","TargetMismatch",{Scope:raw(id())});
  await check("wrong manifest","TargetMismatch",{Manifest:"b".repeat(64)});
  await sql(issue(1,"issue"));
  await check("new business","MembershipRequired");
  await sql(member(B,1,"enroll"));
  const inherited=await check("enrolled","ParentSelected",{},parent,1);
  assert.equal(inherited.Membership.Revision,1);
  assert.equal(inherited.Parent.Current,true);
  assert.ok(Number.isFinite(Date.parse(inherited.Parent.NotBefore)));
  assert.equal(inherited.Parent.ExpiresAt,null);
  await sql(op(B,1,"exclude"));
  assert.equal((await check("operation excluded","Excluded")).Operation.Action,"exclude");
  await sql(op(B,2,"direct"));
  await check("direct required","ExactRequired");
  await sql(op(B,3,"inherit")+event("service",null,B,1,"exclude"));
  assert.equal((await check("service excluded","Excluded")).Service.Action,"exclude");
  await sql(event("service",null,B,2,"clear"));
  assert.equal((await check("cleared","ParentSelected",{},parent,1)).Service.Revision,2);
  await sql(member(B,2,"remove"));
  assert.equal((await check("removed","MembershipRequired")).Membership.Action,"remove");
  await sql(member(B,3,"enroll")+member(A,1,"enroll"));
  await check("direct preferred","ExactSelected",first,legacy,1);
  await sql(event("service",null,A,1,"exclude"));
  await check("direct excluded","Excluded",first);
  await sql(event("service",null,A,2,"clear"));
  await sql(`INSERT INTO identity_access.service_operation_mandate_events VALUES
    (${scope},'fixture',${legacy},2,1,'revoked',${principal},${client},${key},1,${model},
      ${tenant},${a},'business','A',${start},NULL);`);
  assert.equal((await check("revoked direct","ExactRequired",first)).Direct[0].Action,"revoked");
  await sql(op(A,1,"inherit"));
  await check("no fallback","DirectHistoryRequiresReview",first);
  await sql(issue(2,"revoke"));
  assert.equal((await check("revoked parent","ParentRequired")).Parent.Action,"revoke");
  await sql(`UPDATE identity_access.resource_scopes SET row_version=row_version+1 WHERE resource_scope_id=${b};`);
  assert.equal((await check("changed resource","InvalidSnapshot")).Membership.Pinned,false);
  await sql(`UPDATE identity_access.resource_scopes SET status=2,row_version=row_version+1 WHERE resource_scope_id=${b};`);
  await check("disabled");
  await sql(`UPDATE identity_access.resource_scopes SET status=1,row_version=row_version+1 WHERE resource_scope_id=${b};`);
  await check("reactivated without enrollment","InvalidSnapshot");
  return cases;
}

export function verify(root,cases){
  const dll=join(root,"scripts/service-identity/service-mandate-resolution/bin/Release/net10.0/IdentityAccess.Qualification.ServiceMandateResolution.dll");
  const output=execFileSync("dotnet",[dll],{input:JSON.stringify(cases),encoding:"utf8",timeout:30000}).trim();
  assert.equal(output,"GI04_RESOLVER_GREEN CASES="+cases.length+" AUTHORITY=NOT_GRANTED");
  return output;
}
