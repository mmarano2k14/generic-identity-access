// Node 24. Exercise the checkout directly, including when dist is absent or stale.
import {root,hooks} from "./mandate-sdk-source.mjs";
import {test} from "node:test";
import assert from "node:assert/strict";

try {
  await import(new URL("test/service-operation-mandates.test.mjs",root));
  await import(new URL("test/effective-service-mandates.test.mjs",root));
  const {bindServiceMandateGovernance}=await import("../../packages/auth/src/service-identity.ts");
  test("human governance binding keeps context and forwards the reviewed object",()=>{
    const context={},target={},review={};
    const client={previewMandatePlan:(...args)=>args,approveMandatePlan:(...args)=>args};
    const api=bindServiceMandateGovernance(client,context);
    assert.equal(api.preview(target)[0],context);
    assert.equal(api.preview(target)[1],target);
    assert.equal(api.approve(review)[0],context);
    assert.equal(api.approve(review)[1],review);
  });
}finally{hooks.deregister();}
