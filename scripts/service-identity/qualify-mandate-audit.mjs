import assert from "node:assert/strict";

export async function qualifyAudit({sql,read,id,scope,principal,client,tenant,other,a,b,parent,legacy,key,
  issue,member,op,A,B}){
  const ddl=read("docs/service-identity/schema-candidates/0039_service_mandate_audit.sql");
  const table="identity_access.service_mandate_audit_details",base="identity_access.service_authorization_events";
  await sql("BEGIN;\n"+ddl+"\nROLLBACK;");
  assert.equal(await sql("SELECT (to_regclass('"+table+"') IS NULL)::int;"),"1");
  const token=id(),assertion=id(),kid=id(),digest="encode(sha256(decode('01','hex')),'hex')";
  await sql("BEGIN;\n"+ddl+"\nCOMMIT;");
  await sql(`SET search_path TO identity_access,pg_catalog;
    INSERT INTO service_client_keys VALUES (${client},${kid},${scope},'fixture',${principal},
      decode('01','hex'),${digest},now(),now()+interval '1 hour');
    INSERT INTO service_assertion_replay_receipts VALUES (${client},${assertion},${scope},'fixture',${principal},${kid},
      2,2,1,now(),now()+interval '30 seconds',now());
    INSERT INTO service_access_tokens VALUES (${token},repeat('a',64),'fixture','fixture',${client},${assertion},
      ${scope},'fixture',${principal},${kid},${digest},1,repeat('b',64),2,2,1,now(),now()+interval '1 minute',now(),NULL);
    ${issue(1,"issue")}${member(B,1,"enroll")}${op(B,1,"inherit")}${op(A,1,"direct")}`);
  const evaluation=(event,r,t=tenant,decision=4)=>`INSERT INTO ${base} VALUES
    (${event},now(),${token},${scope},'fixture',${principal},${client},${key},1,'asset','registry','read',${t},${r},${decision},NULL);`;
  const insert=(event,fields)=>`INSERT INTO ${table} VALUES (${event},${fields});`;
  const inherited=`'ParentSelected','Tenant',${parent},1,1,1,1,NULL,1,NULL`;
  const direct=`'ExactSelected','Exact',${legacy},1,1,1,NULL,NULL,1,1`;
  const none="'MembershipRequired','None',NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL";
  const first=id(),second=id(),third=id();
  await sql("BEGIN;"+evaluation(first,b)+insert(first,inherited)+evaluation(second,a)+insert(second,direct)
    +evaluation(third,b,tenant,2)+insert(third,none)+"COMMIT;");
  let refused=0;
  async function refuse(q,code){
    await assert.rejects(sql(q),e=>e.code===code);
    refused++;
  }
  for(const [r,t,fields] of [[b,other,inherited],[a,tenant,inherited],[b,tenant,direct],[b,tenant,none],
    [b,tenant,inherited.replace(parent,id())],[b,tenant,inherited.replace(",1,1,1,1,",",1,1,1,2,")],
    [a,tenant,direct.replace(legacy,id())]]){
    const event=id();
    await refuse("BEGIN;"+evaluation(event,r,t)+insert(event,fields)+"COMMIT;","23514");
    assert.equal(await sql(`SELECT count(*) FROM ${base} WHERE event_id=${event};`),"0");
  }
  await refuse(insert(id(),inherited),"23503");
  await refuse(insert(first,inherited),"23505");
  await refuse("UPDATE "+table+" SET reason=reason;","55000");
  await refuse("DELETE FROM "+table+";","55000");
  await refuse("TRUNCATE "+table+";","55000");
  await sql(issue(2,"revoke"));
  assert.equal(await sql(`SELECT count(*) FROM ${base} JOIN ${table} USING(event_id);`),"3");
  assert.equal(await sql(`SELECT count(*) FROM ${base};`),"3");
  return "MANDATE_AUDIT_GREEN PAIRS=3 REFUSED="+refused+" ROLLBACK=7";
}
