import type {
  IdentityIssuedServiceToken, IdentityExactMandateTarget, IdentityEffectiveMandateTarget,
  IdentityExactMandateEvidence, IdentityEffectiveMandateEvidence, IdentityMandatePlanTarget,
  IdentityMandateReviewResult, IdentityMandateImpact, IdentityMandateReview,
} from "../service-identity-contracts.js";
import { IdentityAccessClientError } from "../errors.js";
import { IdentityAccessValueCodec as V, type IdentityJsonObject } from "./IdentityAccessValueCodec.js";

function check(ok: boolean): asserts ok {
  if (!ok) throw new IdentityAccessClientError("protocol");
}
function exactKeys(row: IdentityJsonObject, keys: readonly string[]): void {
  check(Object.keys(row).length === keys.length && keys.every(k => Object.hasOwn(row, k)));
}
function id(value: unknown): string {
  const result = V.uuid(V.text(value));
  check(result !== "00000000-0000-0000-0000-000000000000");
  return result;
}
function instant(value: unknown): number {
  const text = V.timestamp(value);
  check(/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|[+-]\d\d:\d\d)$/u.test(text));
  check(new Date(text.slice(0, 10)).toISOString().slice(0, 10) === text.slice(0, 10));
  return Date.parse(text);
}
function revision(value: unknown): number | null {
  return value === null ? null : V.positiveInteger(value);
}
function count(value: unknown): number {
  return value === 0 ? 0 : V.positiveInteger(value);
}
const common = ["mandateId","mandateVersion","operationKey","identityScopeId","applicationKey","servicePrincipalId",
  "clientId","tenantId","resourceScopeId","scopeType","externalResourceId","modelVersion"] as const;
const meta = ["kind","decision","auditEventId","tokenId","checkedAt","tokenExpiresAt","mandateExpiresAt"];
const versions = ["parentRevision","membershipRevision","serviceRevision","operationRevision","directRevision"] as const;
const effective = ["policyId","source","manifestSha256","resourceVersion"] as const;

export class IdentityAccessMandateCodec {
  static target(target: IdentityExactMandateTarget, token: IdentityIssuedServiceToken, client: string): void {
    for (const key of ["identityScopeId","servicePrincipalId","tenantId","resourceScopeId","mandateId"] as const)
      check(target[key] === id(target[key]));
    for (const key of ["applicationKey","operationKey","scopeType"] as const) check(target[key] === V.slug(target[key]));
    V.nonEmpty(target.externalResourceId);
    V.positiveInteger(target.modelVersion);
    V.positiveInteger(target.mandateVersion);
    check(token.tokenType === "Bearer" && token.tokenId === id(token.tokenId) && target.clientId === client);
    check(instant(token.expiresAt) > Date.now());
  }

  static effective(target: IdentityEffectiveMandateTarget): void {
    check(target.policyId === id(target.policyId) && (target.source === "Tenant" || target.source === "Exact"));
    V.sha256(target.manifestSha256);
    V.positiveInteger(target.resourceVersion);
  }

  static proof(value: unknown, target: IdentityExactMandateTarget, token: IdentityIssuedServiceToken,
    started: number, version: 1): IdentityExactMandateEvidence;
  static proof(value: unknown, target: IdentityEffectiveMandateTarget, token: IdentityIssuedServiceToken,
    started: number, version: 2): IdentityEffectiveMandateEvidence;
  static proof(value: unknown, target: IdentityExactMandateTarget | IdentityEffectiveMandateTarget,
    token: IdentityIssuedServiceToken, started: number, version: 1 | 2): IdentityExactMandateEvidence | IdentityEffectiveMandateEvidence {
    const row = V.object(value);
    exactKeys(row, version === 1 ? [...common,...meta] : [...common,...meta,...effective,...versions]);
    check(row.kind === "SERVICE_OPERATION_CHECK_V" + version && row.decision === "allowed");
    for (const key of common) check(row[key] === target[key]);
    id(row.auditEventId);
    check(row.tokenId === token.tokenId);
    const checked = instant(row.checkedAt), expires = instant(row.tokenExpiresAt), now = Date.now();
    check(now >= started && checked >= started - 5000 && checked <= now + 5000 &&
      expires === instant(token.expiresAt) && expires > Math.max(checked, now));
    if (row.mandateExpiresAt !== null) check(instant(row.mandateExpiresAt) > Math.max(checked, now));
    if (version === 2) {
      check("policyId" in target);
      for (const key of effective) check(row[key] === target[key]);
      for (const key of versions) revision(row[key]);
      check(row.source === "Tenant"
        ? row.parentRevision !== null && row.membershipRevision !== null && row.directRevision === null
        : row.directRevision !== null);
    }
    return Object.freeze({...row}) as unknown as IdentityExactMandateEvidence | IdentityEffectiveMandateEvidence;
  }

  static plan(target: IdentityMandatePlanTarget): void {
    for (const key of ["planId","tenant","principal","client"] as const) check(target[key] === id(target[key]));
    const actions = {parent:["issue","renew","revoke"],membership:["enroll","remove"],
      operation:["exclude","inherit","direct"],service:["exclude","clear"]};
    check(Object.hasOwn(actions,target.stream) && actions[target.stream].includes(target.action));
  }

  static review(value: unknown, target: IdentityMandatePlanTarget, previous?: IdentityMandateReview): IdentityMandateReviewResult {
    const envelope = V.object(value), row = V.object(envelope.review);
    exactKeys(envelope, ["approved","review","impact","executionAuthority"]);
    check(envelope.approved === (previous !== undefined) && envelope.impact === "CANDIDATE_SELECTION_ONLY" &&
      envelope.executionAuthority === "NOT_GRANTED");
    const pins = ["planId","stream","action","tenant","principal","client"] as const;
    exactKeys(row,[...pins,"digest","resources","added","removed","impacts"]);
    for (const key of pins) check(row[key] === target[key]);
    const digest = V.text(row.digest);
    check(/^[A-F0-9]{64}$/u.test(digest));
    const seen = new Set<string>();
    const impacts = V.array(row.impacts, entry => {
      const r = V.object(entry);
      exactKeys(r, ["resource","operation","expectedRevision","before","after","reason","serviceException",
        "operationException","resourceVersion","parentId","parentVersion","starts","expires"]);
      const resource = id(r.resource), operation = V.slug(V.text(r.operation)), key = resource + "/" + operation;
      check(!seen.has(key) && r.resource === resource && r.operation === operation);
      seen.add(key);
      count(r.expectedRevision);
      V.positiveInteger(r.resourceVersion);
      check(["None","Tenant","Exact"].includes(V.text(r.before)) && ["None","Tenant","Exact"].includes(V.text(r.after)));
      check(["InvalidSnapshot","TargetMismatch","Excluded","ConflictingSelection","MembershipRequired",
        "DirectHistoryRequiresReview","ExactRequired","ParentRequired","ExactSelected","ParentSelected"].includes(V.text(r.reason)));
      check(r.serviceException === null || r.serviceException === "exclude" || r.serviceException === "clear");
      check(r.operationException === null || ["direct","inherit","exclude"].includes(V.text(r.operationException)));
      if (r.parentId === null) check(r.parentVersion === null && r.starts === null && r.expires === null);
      else {
        id(r.parentId);
        V.positiveInteger(r.parentVersion);
        const start = instant(r.starts);
        if (r.expires !== null) check(instant(r.expires) > start);
      }
      return Object.freeze({...r}) as unknown as IdentityMandateImpact;
    });
    const resources = V.positiveInteger(row.resources), added = count(row.added), removed = count(row.removed);
    check(resources === new Set(impacts.map(i => i.resource)).size &&
      added === impacts.filter(i => i.before === "None" && i.after !== "None").length &&
      removed === impacts.filter(i => i.before !== "None" && i.after === "None").length);
    const review = Object.freeze({...row, impacts:Object.freeze(impacts)}) as unknown as IdentityMandateReview;
    if (previous) {
      check(previous.digest === digest && previous.resources === resources && previous.added === added &&
        previous.removed === removed && previous.impacts.length === impacts.length);
      for (const [index, impact] of impacts.entries()) {
        const prior = previous.impacts[index];
        check(prior !== undefined && Object.entries(impact).every(([k,v]) => prior[k as keyof IdentityMandateImpact] === v));
      }
    }
    return Object.freeze({approved:previous !== undefined, review, impact:"CANDIDATE_SELECTION_ONLY", executionAuthority:"NOT_GRANTED"});
  }
}
