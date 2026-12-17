import test from "node:test";
import assert from "node:assert/strict";
import {extendMonths,exactExpiry} from "../src/pages/mandate-validity.ts";
test("calendar month clamping and expiry validation",()=>{
  assert.equal(extendMonths(Date.parse("2028-01-31T13:30"),1),"2028-02-29T13:30");
  assert.equal(extendMonths(Date.parse("2026-12-31T09:00"),2),"2027-02-28T09:00");
  assert.equal(exactExpiry("2027-02-29T09:00",0),null);
  const target="2028-02-29T13:30";
  assert.equal(exactExpiry(target,Date.parse(target)),null);
  assert.equal(exactExpiry(target,0),new Date(target).toISOString());
});
