"use client";

import { useMemo, useState, useSyncExternalStore } from "react";
import type { IdentityMandatePlanTarget, IdentityMandateReview } from "@generic-identity/contracts";
import { IdentityButton, IdentityTable } from "../components/index";
import { ServiceMandateReviewSession, type ReviewActions } from "./ServiceMandateReviewSession";

export interface ServiceMandateOption {
  readonly label: string;
  readonly target: IdentityMandatePlanTarget;
}

export interface ServiceMandateGovernance {
  /** Non-secret UI boundary. Change on session, route, permission or prepared inventory changes. */
  readonly contextKey: string;
  readonly plans: readonly ServiceMandateOption[];
  readonly actions: ReviewActions;
  readonly resourceNames?: Readonly<Record<string,string>>;
}

const paths = {Tenant:"Inherited", Exact:"Direct", None:"No path"};
const messages = {
  idle:"Preview a plan to inspect its impact before approval.",
  loading:"Loading the current registry state…",
  saving:"Recording the reviewed change…",
  approved:"Change recorded. Preview again to inspect the latest state.",
  denied:"Access denied. Check your mandate administration permissions.",
  conflict:"The registry changed. Preview again before approving.",
  failed:"The preview could not be verified. No approval was sent.",
  uncertain:"Approval could not be confirmed. Check the registry and audit history before retrying.",
  review:"These paths still require a live machine identity and RBAC check.",
};

function ImpactTable({review, governance}: {review: IdentityMandateReview; governance: ServiceMandateGovernance}) {
  const [page,setPage] = useState(0);
  const size = 25, total = review.impacts.length;
  return <>
    <p><strong>{review.resources}</strong> resources · <strong>{total}</strong> operation checks ·
      <strong> {review.added}</strong> paths added · <strong>{review.removed}</strong> removed</p>
    <IdentityTable caption="Mandate paths by resource and operation">
      <thead><tr><th>Resource</th><th>Operation</th><th>Before</th><th>After</th><th>Exceptions after change</th><th>Parent mandate</th></tr></thead>
      <tbody>{review.impacts.slice(page*size,(page+1)*size).map(row =>
        <tr key={row.resource+"/"+row.operation}>
          <td><strong>{governance.resourceNames?.[row.resource]}</strong><div><code>{row.resource}</code></div>
            <small>Resource v{row.resourceVersion}</small></td>
          <td>{row.operation}<div className="gi-muted">Expected revision {row.expectedRevision}</div></td>
          <td>{paths[row.before]}</td>
          <td><strong>{paths[row.after]}</strong><div className="gi-muted">{row.reason}</div></td>
          <td>Service · {row.serviceException ?? "none"}<div>Operation · {row.operationException ?? "none"}</div></td>
          <td>{row.parentId ? <><code>{row.parentId}</code><div>v{row.parentVersion} · {row.expires ? "Until "+row.expires : "Standing"}</div>
            {row.starts ? <small>From {row.starts}</small> : null}</> : "None"}</td>
        </tr>)}</tbody>
    </IdentityTable>
    {total > size ? <div className="gi-service-pager">
      <IdentityButton disabled={page===0} onClick={()=>setPage(page-1)}>Previous impacts</IdentityButton>
      <span>{page*size+1}–{Math.min(total,(page+1)*size)} of {total}</span>
      <IdentityButton disabled={(page+1)*size>=total} onClick={()=>setPage(page+1)}>Next impacts</IdentityButton>
    </div> : null}
    <details><summary>Review digest</summary><code style={{overflowWrap:"anywhere"}}>{review.digest}</code></details>
  </>;
}

function PlanReview({plan, governance, canManage,lock}: {
  plan: ServiceMandateOption; governance: ServiceMandateGovernance; canManage: boolean; lock: (locked:boolean)=>void;
}) {
  const writable = canManage && !!governance.actions.approve;
  const session = useMemo(() => new ServiceMandateReviewSession(plan.target,governance.actions,writable),
    [plan.target,governance.actions,writable]);
  const state = useSyncExternalStore(session.subscribe,session.snapshot,session.snapshot);
  async function approve() {
    lock(true);
    await session.approve();
    lock(session.snapshot().phase === "uncertain");
  }
  const busy = state.phase === "loading" || state.phase === "saving";
  const alert = ["failed","denied","conflict","uncertain"].includes(state.phase);
  return <div aria-busy={busy}>
    <dl className="gi-definition-list">
      <dt>Tenant</dt><dd><code>{plan.target.tenant}</code></dd>
      <dt>Principal</dt><dd><code>{plan.target.principal}</code></dd>
      <dt>Client registration</dt><dd><code>{plan.target.client}</code></dd>
      <dt>Change</dt><dd>{plan.target.stream} · <strong>{plan.target.action}</strong></dd>
    </dl>
    <IdentityButton disabled={busy || state.phase==="uncertain"} onClick={()=>void session.preview()}>Preview impact</IdentityButton>
    <p role={alert ? "alert" : "status"}>{messages[state.phase]}</p>
    {"review" in state ? <>
      <ImpactTable key={state.review.digest} review={state.review} governance={governance} />
      {writable ? <div className="gi-service-row-actions">
        <label><input type="checkbox" checked={state.confirmed} disabled={busy}
          onChange={event=>session.confirm(event.currentTarget.checked)} /> I reviewed the affected resources and operations</label>
        <IdentityButton variant={state.review.removed ? "danger" : "primary"} disabled={busy || !state.confirmed}
          onClick={()=>void approve()}>Approve change</IdentityButton>
      </div> : <p>Read-only access</p>}
    </> : null}
  </div>;
}

export function ServiceMandateGovernancePanel({governance,principalId,canManage}: {
  governance: ServiceMandateGovernance; principalId: string | null; canManage: boolean;
}) {
  const [locked,setLocked] = useState(false);
  const [selected,setSelected] = useState("");
  const plans = governance.plans.filter(p=>principalId===null || p.target.principal===principalId);
  const plan = plans.find(p=>p.target.planId===selected);
  if (!governance.contextKey.trim() || new Set(plans.map(p=>p.target.planId)).size !== plans.length)
    return <p role="alert">The prepared mandate plans are unavailable.</p>;
  return <section aria-label="Tenant mandates">
    <h3>Tenant mandates</h3>
    {plans.length ? <label>Prepared change <select disabled={locked} value={plan?.target.planId ?? ""} onChange={e=>setSelected(e.currentTarget.value)}>
      <option value="">Select a plan</option>
      {plans.map(p=><option key={p.target.planId} value={p.target.planId}>{p.label} · {p.target.stream} / {p.target.action}</option>)}
    </select></label> : <p>No prepared changes for this principal.</p>}
    {plan ? <PlanReview key={JSON.stringify(plan.target)} plan={plan} governance={governance} canManage={canManage} lock={setLocked} /> : null}
  </section>;
}
