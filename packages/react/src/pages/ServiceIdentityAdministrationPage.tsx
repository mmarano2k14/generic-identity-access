"use client";

import { useRef, useState } from "react";
import type { GenericIdentityServiceIdentityAdministration } from "@generic-identity/auth";
import type {
  IdentityServiceAssignmentRecord, IdentityServiceAssignmentStatus, IdentityServiceClientRecord,
  IdentityServiceKeyRecord, IdentityServicePrincipalRecord, IdentityServiceTokenRecord,
} from "@generic-identity/contracts";
import { IdentityButton, IdentityEmptyState, IdentityInput, IdentityPageFrame, IdentityPanel, IdentityStatus, IdentityTable } from "../components/index";

export interface ServiceIdentityAdministrationPageProps {
  /** Host-owned authenticated actions. Never serialize bearer material or the bound credential into page props. */
  readonly actions: GenericIdentityServiceIdentityAdministration;
  /** UX affordances only; the server always checks the real RBAC capability. */
  readonly canManage?: Readonly<Partial<Record<"principals" | "clients" | "keys" | "assignments" | "tokens", boolean>>>;
}

const pageSize = 50;
const change = (record: { status: number; version: number }, nextStatus: number) =>
  ({ expectedStatus: record.status, nextStatus, expectedVersion: record.version });

function statusLabel(status: number, terminal = "Retired"): string {
  return status === 1 ? "Pending" : status === 2 ? "Active" : status === 3 ? (terminal === "Revoked" ? terminal : "Suspended") : terminal;
}
function LifecycleStatus({ status, terminal = "Retired" }: { status: number; terminal?: string }) {
  return <IdentityStatus label={statusLabel(status, terminal)}
    tone={status === 2 ? "positive" : status === 1 ? "warning" : "negative"} />;
}
function availableTransitions(status: number, terminal = 4): readonly number[] {
  if (terminal === 3) return status === 1 ? [2, 3] : status === 2 ? [3] : [];
  return status === 1 ? [2, 4] : status === 2 ? [3, 4] : status === 3 ? [2, 4] : [];
}
function TransitionButtons({ status, terminal = 4, disabled, onTransition }: {
  status: number; terminal?: number; disabled: boolean; onTransition: (next: number) => void;
}) {
  return <>{availableTransitions(status, terminal).map(next => <IdentityButton key={next}
    disabled={disabled} variant={next === terminal ? "danger" : "secondary"}
    onClick={() => {
      if (next === terminal && !window.confirm("Confirm this terminal transition?")) return;
      onTransition(next);
    }}>{next === 2 ? "Activate" : next === terminal ? terminal === 3 ? "Revoke" : "Retire" : "Suspend"}</IdentityButton>)}</>;
}
function Pager({ offset, count, busy, load }: { offset: number; count: number; busy: boolean; load: (offset: number) => void }) {
  return <div className="gi-page-actions">
    <IdentityButton disabled={busy || offset === 0} onClick={() => load(Math.max(0, offset - pageSize))}>Previous</IdentityButton>
    <span>{count ? offset + 1 : 0}–{offset + count}</span>
    <IdentityButton disabled={busy || count < pageSize} onClick={() => load(offset + pageSize)}>Next</IdentityButton>
  </div>;
}

/** Reusable, human-admin-only UI; consumers provide authenticated callbacks and the current scope. */
export function ServiceIdentityAdministrationPage({ actions, canManage = {} }: ServiceIdentityAdministrationPageProps) {
  const [busy, setBusy] = useState(false), [error, setError] = useState("");
  const running = useRef(false);
  const [principals, setPrincipals] = useState<readonly IdentityServicePrincipalRecord[]>([]);
  const [principalOffset, setPrincipalOffset] = useState(0);
  const [displayName, setDisplayName] = useState(""), [principalId, setPrincipalId] = useState("");
  const [clientId, setClientId] = useState(""), [client, setClient] = useState<IdentityServiceClientRecord | null>(null);
  const [keyId, setKeyId] = useState(""), [key, setKey] = useState<IdentityServiceKeyRecord | null>(null);
  const [publicDer, setPublicDer] = useState(""), [notBefore, setNotBefore] = useState(""), [keyExpiry, setKeyExpiry] = useState("");
  const [tenantId, setTenantId] = useState(""), [policyId, setPolicyId] = useState("");
  const [policyVersion, setPolicyVersion] = useState("1"), [modelVersion, setModelVersion] = useState("1");
  const [resourceId, setResourceId] = useState("");
  const [assignments, setAssignments] = useState<readonly IdentityServiceAssignmentRecord[]>([]);
  const [assignmentOffset, setAssignmentOffset] = useState(0);
  const [tokens, setTokens] = useState<readonly IdentityServiceTokenRecord[]>([]);
  const [tokenOffset, setTokenOffset] = useState(0);

  async function run(work: () => Promise<void>): Promise<void> {
    if (running.current) return;
    running.current = true; setBusy(true); setError("");
    try { await work(); }
    catch { setError("The operation was not confirmed. Check authorization and reload the current state before retrying."); }
    finally { running.current = false; setBusy(false); }
  }
  async function loadPrincipals(offset = 0) {
    const rows = await actions.listPrincipals({ offset, limit: pageSize });
    setPrincipals(rows); setPrincipalOffset(offset);
  }
  async function loadAssignments(offset = 0) {
    const rows = await actions.listAssignments(principalId, tenantId, { offset, limit: pageSize });
    setAssignments(rows); setAssignmentOffset(offset);
  }
  async function loadTokens(offset = 0) {
    const rows = await actions.listTokens(clientId, { offset, limit: pageSize });
    setTokens(rows); setTokenOffset(offset);
  }
  function selectPrincipal(id: string) {
    setPrincipalId(id); setAssignments([]); setAssignmentOffset(0);
  }
  function selectClient(id: string) {
    setClientId(id); setClient(null); setKeyId(""); setKey(null); setTokens([]); setTokenOffset(0);
  }

  return <IdentityPageFrame title="Service identities"
    description="Manage non-human principals, reserved clients, public verification keys, exact policy assignments and token revocation.">
    {error ? <p role="alert">{error}</p> : null}
    {busy ? <p role="status">Working…</p> : null}
    <IdentityPanel title="Service principals" description="A registered principal starts pending. Activation does not grant business permissions.">
      <IdentityButton disabled={busy} onClick={() => void run(() => loadPrincipals())}>Load principals</IdentityButton>
      {canManage.principals ? <form onSubmit={event => { event.preventDefault(); void run(async () => {
        const created = await actions.registerPrincipal(displayName); setDisplayName(""); selectPrincipal(created.servicePrincipalId);
        await loadPrincipals();
      }); }}>
        <label>Display name <IdentityInput required maxLength={256} disabled={busy} value={displayName} onChange={event => setDisplayName(event.target.value)} /></label>
        <IdentityButton type="submit" variant="primary" disabled={busy || !displayName.trim()}>Register principal</IdentityButton>
      </form> : null}
      {principals.length ? <IdentityTable caption="Service principals"><thead><tr><th>Name</th><th>Principal ID</th><th>Status</th><th>Version</th><th>Actions</th></tr></thead>
        <tbody>{principals.map(row => <tr key={row.servicePrincipalId}>
          <td>{row.displayName}</td><td><code>{row.servicePrincipalId}</code></td><td><LifecycleStatus status={row.status} /></td><td>{row.version}</td>
          <td><IdentityButton disabled={busy} onClick={() => selectPrincipal(row.servicePrincipalId)}>Select</IdentityButton>
            {canManage.principals ? <TransitionButtons disabled={busy} status={row.status} onTransition={next => void run(async () => {
              await actions.transitionPrincipal(row.servicePrincipalId, change(row, next)); await loadPrincipals(principalOffset);
            })} /> : null}</td>
        </tr>)}</tbody></IdentityTable> : <IdentityEmptyState title="No principals loaded" />}
      <Pager offset={principalOffset} count={principals.length} busy={busy} load={offset => void run(() => loadPrincipals(offset))} />
    </IdentityPanel>

    <IdentityPanel title="Service client" description="Select a logical client ID from the approved deployment inventory. Registration never publishes a new reservation.">
      <label>Reserved client ID <IdentityInput value={clientId} disabled={busy} placeholder="svc-…" onChange={event => selectClient(event.target.value)} /></label>
      <IdentityButton disabled={busy || !clientId} onClick={() => void run(async () => { setClient(await actions.getClient(clientId)); })}>Load client</IdentityButton>
      {canManage.clients && !client ? <IdentityButton disabled={busy || !clientId} onClick={() => void run(async () => { setClient(await actions.registerClient(clientId)); })}>Register reserved client</IdentityButton> : null}
      {client ? <div><p>Principal: <code>{client.servicePrincipalId}</code> · Version {client.version}</p><LifecycleStatus status={client.status} />
        <IdentityButton disabled={busy} onClick={() => selectPrincipal(client.servicePrincipalId)}>Select principal</IdentityButton>
        {canManage.clients ? <TransitionButtons disabled={busy} status={client.status} onTransition={next => void run(async () => {
          setClient(await actions.transitionClient(clientId, change(client, next)));
        })} /> : null}</div> : null}
    </IdentityPanel>

    <IdentityPanel title="Public verification keys" description="Only public SPKI DER material is accepted. Keep the private signing key in the workload's protected key store.">
      <label>Key ID <IdentityInput value={keyId} disabled={busy} onChange={event => { setKeyId(event.target.value); setKey(null); }} /></label>
      <IdentityButton disabled={busy || !clientId || !keyId} onClick={() => void run(async () => { setKey(await actions.getKey(clientId, keyId)); })}>Load key</IdentityButton>
      {key ? <div><p>Public fingerprint: <code>{key.publicKeySha256}</code></p><p>Valid until: {key.expiresAt} · Version {key.version}</p><LifecycleStatus status={key.status} terminal="Revoked" />
        {canManage.keys ? <TransitionButtons disabled={busy} terminal={3} status={key.status} onTransition={next => void run(async () => {
          setKey(await actions.transitionKey(clientId, key.keyId, change(key, next)));
        })} /> : null}</div> : null}
      {canManage.keys ? <form onSubmit={event => { event.preventDefault(); void run(async () => {
        const created = await actions.registerKey(clientId, { publicKeyDer: publicDer, notBefore, expiresAt: keyExpiry });
        setKey(created); setKeyId(created.keyId); setPublicDer("");
      }); }}>
        <label>Base64 public key DER <IdentityInput required value={publicDer} maxLength={1368} disabled={busy} onChange={event => setPublicDer(event.target.value)} /></label>
        <label>Not before (UTC ISO 8601) <IdentityInput required value={notBefore} disabled={busy} onChange={event => setNotBefore(event.target.value)} /></label>
        <label>Expires at (UTC ISO 8601) <IdentityInput required value={keyExpiry} disabled={busy} onChange={event => setKeyExpiry(event.target.value)} /></label>
        <IdentityButton type="submit" variant="primary" disabled={busy || !clientId || !publicDer || !notBefore || !keyExpiry}>Register public key</IdentityButton>
      </form> : null}
    </IdentityPanel>

    <IdentityPanel title="Policy assignments" description="An explicit published policy version is assigned to one principal, tenant and optional exact resource scope.">
      <label>Principal ID <IdentityInput value={principalId} disabled={busy} onChange={event => selectPrincipal(event.target.value)} /></label>
      <label>Target tenant ID <IdentityInput value={tenantId} disabled={busy} onChange={event => { setTenantId(event.target.value); setAssignments([]); setAssignmentOffset(0); }} /></label>
      <IdentityButton disabled={busy || !principalId || !tenantId} onClick={() => void run(() => loadAssignments())}>Load assignments</IdentityButton>
      {canManage.assignments ? <form onSubmit={event => { event.preventDefault(); void run(async () => {
        await actions.registerAssignment(principalId, tenantId, { policyId, policyVersion: Number(policyVersion),
          modelVersion: Number(modelVersion), resourceScopeId: resourceId.trim() || null }); await loadAssignments();
      }); }}>
        <label>Managed policy ID <IdentityInput required disabled={busy} value={policyId} onChange={event => setPolicyId(event.target.value)} /></label>
        <label>Published policy version <IdentityInput type="number" min={1} required disabled={busy} value={policyVersion} onChange={event => setPolicyVersion(event.target.value)} /></label>
        <label>Security model version <IdentityInput type="number" min={1} required disabled={busy} value={modelVersion} onChange={event => setModelVersion(event.target.value)} /></label>
        <label>Exact resource scope ID (optional) <IdentityInput disabled={busy} value={resourceId} onChange={event => setResourceId(event.target.value)} /></label>
        <IdentityButton type="submit" variant="primary" disabled={busy || !principalId || !tenantId || !policyId}>Register assignment</IdentityButton>
      </form> : null}
      {assignments.length ? <IdentityTable caption="Retained policy assignments"><thead><tr><th>Policy</th><th>Resource scope</th><th>Status</th><th>Version</th><th>Actions</th></tr></thead>
        <tbody>{assignments.map(row => <tr key={row.assignmentId}><td><code>{row.policyId}</code> v{row.policyVersion} / model {row.modelVersion}</td><td>{row.resourceScopeId ?? "Tenant level"}</td>
          <td><LifecycleStatus status={row.status} terminal="Revoked" /></td><td>{row.version}</td><td>
          {canManage.assignments ? <TransitionButtons disabled={busy} terminal={3} status={row.status} onTransition={next => void run(async () => {
            await actions.transitionAssignment(row, next as IdentityServiceAssignmentStatus); await loadAssignments(assignmentOffset);
          })} /> : null}</td></tr>)}</tbody></IdentityTable> : <IdentityEmptyState title="No assignments loaded" />}
      <Pager offset={assignmentOffset} count={assignments.length} busy={busy} load={offset => void run(() => loadAssignments(offset))} />
    </IdentityPanel>

    <IdentityPanel title="Service access tokens" description="Identifier-only retained metadata for the selected client. Not-revoked does not mean currently eligible.">
      <IdentityButton disabled={busy || !clientId} onClick={() => void run(() => loadTokens())}>Load tokens</IdentityButton>
      {tokens.length ? <IdentityTable caption="Retained tokens"><thead><tr><th>Token ID</th><th>Issued</th><th>Expires</th><th>Revocation</th><th>Actions</th></tr></thead>
        <tbody>{tokens.map(row => <tr key={row.tokenId}><td><code>{row.tokenId}</code></td><td>{row.issuedAt}</td><td>{row.expiresAt}</td><td>{row.revokedAt ?? "Not revoked"}</td><td>
          {canManage.tokens && row.revokedAt === null ? <IdentityButton variant="danger" disabled={busy} onClick={() => {
            if (window.confirm("Revoke this specific service token permanently?")) void run(async () => {
              await actions.revokeToken(clientId, row.tokenId); await loadTokens(tokenOffset);
            });
          }}>Revoke</IdentityButton> : null}</td></tr>)}</tbody></IdentityTable> : <IdentityEmptyState title="No tokens loaded" />}
      <Pager offset={tokenOffset} count={tokens.length} busy={busy} load={offset => void run(() => loadTokens(offset))} />
    </IdentityPanel>
  </IdentityPageFrame>;
}
