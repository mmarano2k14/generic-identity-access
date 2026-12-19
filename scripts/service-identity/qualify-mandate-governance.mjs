import assert from "node:assert/strict";

// Dedicated disposable fixture after the audit checks. No real human credentials.
export async function governance({read,sql,id,scope,tenant,client,principal,a,b}){
  const source=read("src/IdentityAccess.Infrastructure.PostgreSql/Directory/PostgreSqlServiceMandateReviewStore.cs");
  const append=source.split('const string Append = """')[1].split('"""')[0];
  const evidence=source.split('const string Evidence = """')[1].split('"""')[0];
  const locks=source.match(/LOCK TABLE identity_access\.service_governance_events[\s\S]*?IN SHARE MODE NOWAIT/u)[0];
  const bind=(query,values)=>query.replace(/@(\w+)/gu,(_,name)=>{
    assert.ok(Object.hasOwn(values,name),name);
    return values[name];
  });
  const actor=id(),session=id();
  const begin=`BEGIN ISOLATION LEVEL REPEATABLE READ; ${locks};
    SET LOCAL identity_access.actor_identity_scope_id=${scope};
    SET LOCAL identity_access.actor_user_id=${actor};
    SET LOCAL identity_access.actor_session_id=${session};
    SET LOCAL identity_access.actor_client_id='fixture-human';
    SET LOCAL identity_access.actor_application_key='fixture';
    SET LOCAL identity_access.authentication_context_key='local-session';
    SET LOCAL identity_access.correlation_id='review-test';`;
  const ids=[id(),id()];
  function change(index,revision,action,event=ids[index]){
    return bind(append,{id:event,scope,tenant,client,principal,app:"'fixture'",model:1,manifest:"repeat('a',64)",
      stream:"'service'",operation:"NULL",resource:index?b:a,resourceVersion:1,type:"'business'",
      external:index?"'B'":"'A'",revision,action:"'"+action+"'",mandate:"NULL",version:"NULL",start:"NULL",endTime:"NULL"})+";";
  }
  const verify=(who,expires)=>bind(evidence,{ids:"ARRAY["+ids.join(",")+"]::uuid[]",scope,app:"'fixture'",actor:who,
    session,client:"'fixture-human'",context:"'local-session'",correlation:"'review-test'",expiry:expires});
  const table="identity_access.service_governance_events";
  const count=()=>sql("SELECT count(*) FROM "+table+" WHERE stream_kind='service';");
  assert.equal(await count(),"0");
  await assert.rejects(sql("BEGIN READ ONLY;"+change(0,1,"exclude")+"COMMIT;"),e=>e.code==="25006");
  const pair=change(0,1,"exclude")+change(1,1,"exclude");
  const until="now()+interval '1 hour'";
  const reviewed=begin+pair+`DO $$ BEGIN
    IF (${verify(id(),until)})<>0 OR (${verify(actor,"now()-interval '1 second'")})<>0
      OR (${verify(actor,until)})<>2 THEN RAISE EXCEPTION 'Wrong human audit'; END IF;
    END $$;`;
  await sql(reviewed+"ROLLBACK;");
  assert.equal(await count(),"0");
  await sql(reviewed+"COMMIT;");
  assert.equal(await count(),"2");
  await assert.rejects(sql(begin+change(0,2,"clear",id())+change(1,1,"clear",id())+"COMMIT;"),
    e=>e.code==="23514");
  assert.equal(await count(),"2");
  const attempt=()=>sql(begin+change(0,2,"clear",id())+change(1,2,"clear",id())+"COMMIT;");
  const race=await Promise.allSettled([attempt(),attempt()]);
  assert.equal(race.filter(r=>r.status==="fulfilled").length,1);
  assert.ok(["55P03","23514","23505","40001"].includes(race.find(r=>r.status==="rejected").reason.code));
  assert.equal(await count(),"4");
  assert.equal(await sql("SELECT count(*) FROM identity_access.service_governance_heads WHERE stream_kind='service' AND action='clear';"),"2");
  return "GI06_GOVERNANCE_SQL_GREEN READ_ONLY=1 HUMAN_AUDIT=2 BATCH_ROLLBACK=1 RACE_WINNERS=1";
}
