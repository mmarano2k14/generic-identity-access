"use client";

import { ServiceMandateGovernancePanel, type ServiceMandateGovernance } from "./ServiceMandateGovernancePanel";
export type { ServiceMandateGovernance, ServiceMandateOption } from "./ServiceMandateGovernancePanel";
import { useEffect, useRef, useState } from "react";
import { IdentityButton, IdentityDrawer, IdentityEmptyState, IdentityPanel, IdentityStatus, IdentityTable } from "../components/index";

import type { GenericIdentityServiceOperationMandateAdministration } from "@generic-identity/auth";
import type { IdentityServiceOperationMandateEntry, IdentityServiceOperationMandateHead, IdentityServiceOperationMandateTemplate } from "@generic-identity/contracts";

export type ServiceOperationMandateTemplate = IdentityServiceOperationMandateTemplate;
export type ServiceOperationMandateHead = IdentityServiceOperationMandateHead;
export type ServiceOperationMandateEntry = IdentityServiceOperationMandateEntry;
export type ServiceOperationMandateActions = GenericIdentityServiceOperationMandateAdministration;
import { exactExpiry, extendMonths, localMinute, type ValidityChoice } from "./mandate-validity";
const pageSize = 50;
function status(entry: ServiceOperationMandateEntry) {
  const h = entry.head, now = Date.now();
  if (!h) return { label: "Not imported", tone: "warning" as const };
  if (h.eventKind === "revoked") return { label: "Revoked", tone: "negative" as const };
  if (Date.parse(h.notBefore) > now) return { label: "Not yet active", tone: "warning" as const };
  if (h.expiresAt !== null && Date.parse(h.expiresAt) <= now) return { label: "Expired", tone: "warning" as const };
  return { label: "Current head", tone: "positive" as const };
}
function downloadHead(head: ServiceOperationMandateHead) {
  const url = URL.createObjectURL(new Blob([JSON.stringify(head, null, 2) + "\n"], { type: "application/json" }));
  const a = document.createElement("a"); a.href = url; a.download = "mandate-" + head.mandateId + ".json"; a.click();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** Reusable Identity-owned directory. Head state is obtained only from the protected registry API. */
export function ServiceOperationMandates({ actions, principalId, canManage, governance }: {
  governance?: ServiceMandateGovernance | undefined;
  actions: ServiceOperationMandateActions; principalId: string | null; canManage: boolean;
}) {
  const [rows, setRows] = useState<readonly ServiceOperationMandateEntry[]>([]);
  const [offset, setOffset] = useState(0), [loaded, setLoaded] = useState(false), [busy, setBusy] = useState(false);
  const [error, setError] = useState(""), [notice, setNotice] = useState("");
  const [selected, setSelected] = useState<ServiceOperationMandateEntry | null>(null);
  const [transition, setTransition] = useState<"import" | "revoke" | "successor" | null>(null);
  const [confirmed, setConfirmed] = useState(false);
  const [mode,setMode]=useState<"months"|"date"|"permanent">("months");
  const [months,setMonths]=useState("1"), [date,setDate]=useState("");
  const [anchor,setAnchor]=useState(0);
  const localEnd=mode==="months" ? extendMonths(anchor,Number(months)) : date;
  function choice(): ValidityChoice | null {
    if (mode==="permanent") return selected?.head?.expiresAt===null ? null : {validity:"permanent"};
    const expiresAt=exactExpiry(localEnd, Date.now());
    return expiresAt && Date.parse(expiresAt)!==Date.parse(selected?.head?.expiresAt??"") ? {validity:"limited",expiresAt} : null;
  }
  const preview=transition==="successor" ? choice() : null;
  function renew(head:ServiceOperationMandateHead) {
    const start=Math.max(Date.now(),head.expiresAt ? Date.parse(head.expiresAt) : 0);
    setAnchor(start); setMode("months"); setMonths("1"); setDate(extendMonths(start,1));
    setConfirmed(false); setTransition("successor");
  }
  const running = useRef(false);
  async function load(next: number) {
    const result = await actions.list(principalId, next, pageSize);
    setRows(result); setOffset(next); setLoaded(true);
  }
  async function refresh(next = offset) {
    if (running.current) return;
    running.current = true; setBusy(true); setError(""); setNotice("");
    try { await load(next); }
    catch { setRows([]); setLoaded(false); setError("The authoritative mandate directory could not be loaded."); }
    finally { running.current = false; setBusy(false); }
  }
  useEffect(() => { void refresh(0); }, []); // Parent remounts when selected principal changes.
  function choose(row: ServiceOperationMandateEntry) {
    setSelected(row); setTransition(null); setConfirmed(false); setError(""); setNotice("");
  }
  async function commit() {
    if (!selected || !transition || !confirmed || running.current || !canManage) return;
    const validity=choice();
    if (transition==="successor" && !validity) { setConfirmed(false); return; }
    running.current = true; setBusy(true); setError(""); setNotice("");
    const h = selected.head, t = selected.template;
    try {
      if (transition === "import" && h === null) await actions.import(t.mandateId, t.mandateVersion);
      else if (transition === "revoke" && h && h.eventKind !== "revoked") await actions.revoke(h.mandateId, h.mandateVersion, h.revision);
      else if (transition === "successor" && h && h.eventKind !== "revoked" && validity)
        await actions.successor(h.mandateId, h.mandateVersion, h.revision, validity);
      else throw new Error("Invalid lifecycle transition");
      setSelected(null); setTransition(null); setNotice("Operation confirmed by Identity.");
      try { await load(offset); }
      catch { setRows([]); setLoaded(false); setNotice("Operation confirmed; reload the directory before any further mutation."); }
    } catch {
      setSelected(null); setTransition(null); setRows([]); setLoaded(false);
      setError("The operation was not confirmed. Reload the authoritative state before retrying.");
    } finally { running.current = false; setBusy(false); }
  }
  const h = selected?.head, t = selected?.template, current = h ?? t;
  return <IdentityPanel title="Operation mandates" description="Reviewed operation templates and their retained registry heads. A current head does not itself grant access.">
    {governance ? <>
      <ServiceMandateGovernancePanel governance={governance} principalId={principalId} canManage={canManage}
        key={JSON.stringify([governance.contextKey, principalId, canManage])} />
      <h3>Direct mandates</h3>
    </> : null}
    {error ? <p role="alert" className="gi-form-error">{error}</p> : null}
    {notice ? <p role="status">{notice}</p> : null}
    <div className="gi-service-toolbar"><p>{principalId ? "Selected principal" : "All service principals"} · {rows.length} records on this page</p>
      <IdentityButton disabled={busy} onClick={() => void refresh()}>Refresh</IdentityButton></div>
    {rows.length ? <IdentityTable caption="Operation mandates"><thead><tr>
      <th>Operation</th><th>Principal / scope</th><th>Validity</th><th>Status</th><th>Version</th><th>Actions</th>
    </tr></thead><tbody>{rows.map(row => { const item = row.head ?? row.template, state = status(row); return <tr key={item.mandateId}>
      <td><strong>{item.operationKey}</strong><div className="gi-muted"><code>{item.mandateId}</code></div></td>
      <td><code>{item.servicePrincipalId}</code><div className="gi-muted">{item.scopeType} · {item.resourceScopeId}</div></td>
      <td>{item.expiresAt === null ? "Permanent" : <time dateTime={item.expiresAt}>{new Date(item.expiresAt).toLocaleString()}</time>}</td><td><IdentityStatus {...state} /></td>
      <td>{item.mandateVersion}</td><td><IdentityButton disabled={busy} onClick={() => choose(row)}>Open</IdentityButton></td>
    </tr>; })}</tbody></IdentityTable> : loaded ? <IdentityEmptyState title="No operation mandates" description="No reviewed templates are available for this boundary." /> : null}
    {loaded ? <div className="gi-service-pager"><IdentityButton disabled={busy || offset===0} onClick={() => void refresh(Math.max(0,offset-pageSize))}>Previous</IdentityButton>
      <span>{rows.length ? offset+1 : 0}–{offset+rows.length}</span>
      <IdentityButton disabled={busy || rows.length<pageSize} onClick={() => void refresh(offset+pageSize)}>Next</IdentityButton></div> : null}
    {selected && current ? <IdentityDrawer open title={current.operationKey} description="Review the exact operation, actor and resource boundary." busy={busy}
      onClose={() => { if (!busy) setSelected(null); }}
      footer={<><IdentityButton disabled={busy} onClick={() => setSelected(null)}>Close</IdentityButton>
        {transition ? <IdentityButton variant={transition==="revoke"?"danger":"primary"} disabled={busy || !confirmed || (transition==="successor" && !preview)} onClick={() => void commit()}>Confirm {transition==="successor"?"renewal":transition}</IdentityButton> : null}</>}>
      <IdentityStatus {...status(selected)} />
      <dl className="gi-definition-list">{[
        ["Mandate ID", current.mandateId], ["Principal ID", current.servicePrincipalId], ["Client ID", current.clientId],
        ["Tenant", current.tenantId], ["Resource scope", current.resourceScopeId], ["Scope type",current.scopeType],
        ["External resource",current.externalResourceId], ["Model version",String(current.modelVersion)],
        ["Version",String(current.mandateVersion)], ["Revision",String(h?.revision??"Not imported")],
        ["Not before",current.notBefore], ["Expires",current.expiresAt??"Until revoked"]
      ].map(([label,value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>
      {h ? <IdentityButton disabled={busy} onClick={() => downloadHead(h)}>Download current head JSON</IdentityButton> : null}
      {canManage && !transition ? <div className="gi-service-row-actions">
        {!h ? <IdentityButton variant="primary" onClick={() => setTransition("import")}>Import template</IdentityButton> : null}
        {h && h.eventKind !== "revoked" ? <IdentityButton variant="danger" onClick={() => setTransition("revoke")}>Revoke</IdentityButton> : null}
        {h && h.eventKind !== "revoked" && Date.parse(h.notBefore)<=Date.now() ?
          <IdentityButton onClick={() => renew(h)}>Renew</IdentityButton> : null}
      </div> : null}
      {transition ? <div className="gi-form">
        {transition==="successor" ? <fieldset disabled={busy} className="gi-form">
          <legend>Renew mandate · version {current.mandateVersion+1}</legend>
          <p>The new version takes effect immediately. Update consumers pinned to the previous version.</p>
          <label>Validity
            <select value={mode} onChange={e=>{setMode(e.target.value as typeof mode); setConfirmed(false);}}>
              <option value="months">Limited · calendar months</option>
              <option value="date">Limited · exact date and time</option>
              <option value="permanent" disabled={current.expiresAt===null}>Permanent · until revoked</option>
            </select>
          </label>
          {mode==="months" ? <>
            <label>Months from {new Date(anchor).toLocaleString()}
              <input type="number" min={1} step={1} required value={months} onChange={e=>{setMonths(e.target.value);setConfirmed(false);}} />
            </label>
            <div className="gi-service-row-actions">{[1,3,6,12,24].map(n=>
              <IdentityButton key={n} onClick={()=>{setMonths(String(n));setConfirmed(false);}}>{n} mo</IdentityButton>)}</div>
          </> : mode==="date" ? <label>Expiry · {Intl.DateTimeFormat().resolvedOptions().timeZone}
            <input type="datetime-local" step={60} required min={localMinute(new Date())} value={date}
              onChange={e=>{setDate(e.target.value);setConfirmed(false);}} />
          </label> : null}
          <div aria-live="polite">{preview?.validity==="limited" ?
            <><strong>{new Date(preview.expiresAt).toLocaleString()}</strong><div>UTC · {preview.expiresAt}</div>
              {current.expiresAt && Date.parse(preview.expiresAt)<Date.parse(current.expiresAt) ?
                <strong>This shortens the existing validity.</strong> : null}</> :
            preview ? "No scheduled expiry. Live authorization still applies." : "Choose a different, future expiry."}</div>
          <IdentityButton onClick={()=>{setTransition(null);setConfirmed(false);}}>Cancel renewal</IdentityButton>
        </fieldset> : null}
        <label><input type="checkbox" checked={confirmed} onChange={e=>setConfirmed(e.target.checked)} /> {transition==="revoke" ?
          "I confirm permanent revocation of this exact mandate." : (transition==="import" && current.expiresAt===null) || (transition==="successor" && mode==="permanent") ?
          "I approve this exact standing mandate until revoked, subject to live authorization." : "I approve this exact lifecycle transition."}</label>
      </div> : null}
    </IdentityDrawer> : null}
  </IdentityPanel>;
}
