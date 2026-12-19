import test from "node:test";
import assert from "node:assert/strict";
import {ServiceMandateReviewSession} from "../../packages/react/src/pages/ServiceMandateReviewSession.ts";

const target={planId:"plan",tenant:"tenant",principal:"principal",client:"registration",stream:"membership",action:"enroll"};
const review={...target,digest:"A".repeat(64),resources:1,added:1,removed:0,impacts:[{resource:"site-a",operation:"read-asset"}]};
const preview={approved:false,executionAuthority:"NOT_GRANTED",impact:"CANDIDATE_SELECTION_ONLY",review};
const approved={...preview,approved:true};
function setup(options={},manage=true){
  const calls=[];
  const session=new ServiceMandateReviewSession(target,{
    preview:async selected=>{calls.push("preview");assert.deepEqual(selected,target);return preview;},
    approve:async value=>{calls.push("approve");assert.deepEqual(value,review);return approved;},
    ...options,
  },manage);
  return {session,calls};
}
test("no implicit preview or approval, confirmation is single use",async()=>{
  const {session,calls}=setup();
  assert.deepEqual(calls,[]);
  await session.preview();
  await session.approve();
  assert.deepEqual(calls,["preview"]);
  session.confirm(true);
  await Promise.all([session.approve(),session.approve()]);
  assert.deepEqual(calls,["preview","approve"]);
  assert.deepEqual(session.snapshot(),{phase:"approved"});
});
test("read-only permission or missing host callback prevents approval",async()=>{
  for(const {session,calls} of [setup({},false),setup({approve:undefined})]){
    await session.preview();session.confirm(true);await session.approve();
    assert.equal(session.snapshot().confirmed,false);
    assert.deepEqual(calls,["preview"]);
  }
});
test("new preview drops prior confirmation and does not overlap",async()=>{
  const {session,calls}=setup();
  await session.preview();session.confirm(true);
  await Promise.all([session.preview(),session.preview(),session.approve()]);
  assert.equal(session.snapshot().confirmed,false);
  assert.deepEqual(calls,["preview","preview"]);
});
test("mismatched plans, principals, client registrations, tenants and authority never reach review",async()=>{
  for(const key of Object.keys(target)){
    const {session}=setup({preview:async()=>({...preview,review:{...review,[key]:"foreign"}})});
    await session.preview();assert.deepEqual(session.snapshot(),{phase:"failed"});
  }
  for(const diff of [{approved:true},{executionAuthority:"GRANTED"},{impact:"allowed"}]){
    const {session}=setup({preview:async()=>({...preview,...diff})});
    await session.preview();assert.deepEqual(session.snapshot(),{phase:"failed"});
  }
});
test("conflict discards the review and requires fresh confirmation",async()=>{
  const {session}=setup({approve:async()=>{throw {httpStatus:409};}});
  await session.preview();session.confirm(true);await session.approve();
  assert.deepEqual(session.snapshot(),{phase:"conflict"});
  await session.preview();assert.equal(session.snapshot().confirmed,false);
});
test("denial clears data and exception text stays private",async()=>{
  for(const httpStatus of [401,403]){
    const {session}=setup({approve:async()=>{throw {httpStatus,message:"private"};}});
    await session.preview();session.confirm(true);await session.approve();
    assert.deepEqual(session.snapshot(),{phase:"denied"});
  }
});
test("unknown outcome or changed digest blocks replay",async()=>{
  for(const approve of [async()=>{throw Error("timeout");},async()=>({...approved,review:{...review,digest:"B".repeat(64)}})]){
    const {session}=setup({approve});
    await session.preview();session.confirm(true);await session.approve();
    await session.preview();session.confirm(true);await session.approve();
    assert.deepEqual(session.snapshot(),{phase:"uncertain"});
  }
});
