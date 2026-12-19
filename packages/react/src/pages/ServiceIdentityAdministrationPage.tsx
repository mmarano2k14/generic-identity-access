"use client";

import { useId, useRef, useState, type ReactNode } from "react";
import type { ServiceMandateGovernance } from "./ServiceMandateGovernancePanel";
import { ServiceOperationMandates, type ServiceOperationMandateActions } from "./ServiceOperationMandates";
import { ServiceIdentityHelp } from "./ServiceIdentityHelp";
import type { GenericIdentityServiceIdentityAdministration } from "@generic-identity/auth";
import type {
  IdentityServiceAssignmentRecord, IdentityServiceAssignmentStatus, IdentityServiceClientRecord,
  IdentityServiceKeyRecord, IdentityServicePrincipalRecord, IdentityServiceTokenRecord,
} from "@generic-identity/contracts";
import { IdentityButton, IdentityDrawer, IdentityEmptyState, IdentityInput, IdentityPageFrame, IdentityPanel, IdentityStatus, IdentityTable } from "../components/index";

export interface ServiceIdentityAdministrationPageProps {
  /** Host-owned authenticated callbacks; no bearer or bound credential in props. */
  readonly actions: GenericIdentityServiceIdentityAdministration;
  /** UX affordances only. Backend authority remains mandatory on every operation. */
  readonly canManage?: Readonly<Partial<Record<"principals" | "clients" | "keys" | "assignments" | "tokens", boolean>>>;
  /** Optional first authenticated page, requested by the host with offset 0 and limit 50. */
  readonly initialPrincipals?: readonly IdentityServicePrincipalRecord[];
  readonly mandateActions?: ServiceOperationMandateActions | undefined;
  readonly mandateGovernance?: ServiceMandateGovernance | undefined;
  readonly canManageMandates?: boolean;
  readonly initialSection?: Section;
}

const pageSize = 50;
type Section = "principals" | "clients" | "keys" | "assignments" | "tokens" | "mandates";
const sections: readonly { key: Section; label: string }[] = [
  { key: "principals", label: "Principals" },
  { key: "clients", label: "Service clients" },
  { key: "keys", label: "Verification keys" },
  { key: "assignments", label: "Policy assignments" },
  { key: "tokens", label: "Access tokens" },
  { key: "mandates", label: "Operation mandates" },
];
type EditorKind = "principal" | "client-lookup" | "client-register" | "key-lookup" | "key-register" | "scope" | "assignment";
type DrawerState =
  | { kind: EditorKind }
  | { kind: "details"; title: string; description: string; facts: readonly [string, string][]; status: number; terminal: 3 | 4; manage: boolean; transition: (next: number) => Promise<void>; refresh: () => Promise<void> }
  | { kind: "confirm"; title: string; description: string; facts: readonly [string, string][]; danger: boolean; mutate: () => Promise<void>; refresh: () => Promise<void> };

function LifecycleStatus({ status, terminal = 4 }: { status: number; terminal?: 3 | 4 }) {
  const label = status === 1 ? "Pending" : status === 2 ? "Active" : status === 3 && terminal === 4 ? "Suspended" : terminal === 3 ? "Revoked" : "Retired";
  return <IdentityStatus label={label} tone={status === 2 ? "positive" : status === 1 ? "warning" : "negative"} />;
}
function transitions(status: number, terminal: 3 | 4): readonly number[] {
  return terminal === 3 ? status === 1 ? [2, 3] : status === 2 ? [3] : [] :
    status === 1 ? [2, 4] : status === 2 ? [3, 4] : status === 3 ? [2, 4] : [];
}
function transitionLabel(next: number, terminal: 3 | 4): string {
  return next === 2 ? "Activate" : next === terminal ? terminal === 3 ? "Revoke" : "Retire" : "Suspend";
}
const change = (record: { status: number; version: number }, nextStatus: number) =>
  ({ expectedStatus: record.status, nextStatus, expectedVersion: record.version });
const text = (data: FormData, name: string) => String(data.get(name) ?? "").trim();
function Pager({ offset, count, busy, load }: { offset: number; count: number; busy: boolean; load: (offset: number) => void }) {
  return <div className="gi-service-pager">
    <IdentityButton disabled={busy || offset === 0} onClick={() => load(Math.max(0, offset - pageSize))}>Previous</IdentityButton>
    <span aria-live="polite">{count ? offset + 1 : 0}–{offset + count}</span>
    <IdentityButton disabled={busy || count < pageSize} onClick={() => load(offset + pageSize)}>Next</IdentityButton>
  </div>;
}
function Field({ label, hint, children }: { label: string; hint?: string; children: ReactNode }) {
  return <label className="gi-field"><span className="gi-field-label">{label}</span>{children}{hint ? <small className="gi-field-hint">{hint}</small> : null}</label>;
}
function Facts({ rows }: { rows: readonly [string, string][] }) {
  return <dl className="gi-definition-list">{rows.map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>;
}
function Toolbar({ description, children }: { description: string; children: ReactNode }) {
  return <div className="gi-service-toolbar"><p className="gi-muted">{description}</p><div>{children}</div></div>;
}

/** Reusable administration workspace; no client-side grants, implicit activation or invented inventories. */
export function ServiceIdentityAdministrationPage({ actions, canManage = {}, initialPrincipals, mandateActions, mandateGovernance, canManageMandates = false, initialSection = "principals" }: ServiceIdentityAdministrationPageProps) {
  const [section, setSection] = useState<Section>(initialSection === "mandates" && !mandateActions ? "principals" : initialSection);
  const [drawer, setDrawer] = useState<DrawerState | null>(null);
  const [busy, setBusy] = useState(false), [error, setError] = useState(""), [notice, setNotice] = useState("");
  const running = useRef(false);
  const formId = useId();
  const [principals, setPrincipals] = useState<readonly IdentityServicePrincipalRecord[]>(initialPrincipals ?? []);
  const [principalsLoaded, setPrincipalsLoaded] = useState(initialPrincipals !== undefined);
  const [principalOffset, setPrincipalOffset] = useState(0);
  const [principalId, setPrincipalId] = useState("");
  const [principalName, setPrincipalName] = useState("");
  const [clientId, setClientId] = useState("");
  const [client, setClient] = useState<IdentityServiceClientRecord | null>(null);
  const [key, setKey] = useState<IdentityServiceKeyRecord | null>(null);
  const [tenantId, setTenantId] = useState("");
  const [assignments, setAssignments] = useState<readonly IdentityServiceAssignmentRecord[]>([]);
  const [assignmentsLoaded, setAssignmentsLoaded] = useState(false);
  const [assignmentOffset, setAssignmentOffset] = useState(0);
  const [tokens, setTokens] = useState<readonly IdentityServiceTokenRecord[]>([]);
  const [tokensLoaded, setTokensLoaded] = useState(false);
  const [tokenOffset, setTokenOffset] = useState(0);

  function open(next: DrawerState) {
    if (running.current) return;
    setError(""); setNotice(""); setDrawer(next);
  }
  function close() { if (!running.current) { setDrawer(null); setError(""); } }
  async function run(work: () => Promise<void>): Promise<void> {
    if (running.current) return;
    running.current = true; setBusy(true); setError(""); setNotice("");
    try { await work(); }
    catch { setError("The operation was not confirmed. Reload the authoritative state before retrying."); }
    finally { running.current = false; setBusy(false); }
  }
  async function committed(work: () => Promise<void>, refresh?: () => Promise<void>) {
    await work();
    setDrawer(null);
    setNotice("Operation confirmed by Identity.");
    if (refresh) {
      try { await refresh(); }
      catch { setNotice("Operation confirmed by Identity, but the refresh failed. Reload the current state; do not repeat the mutation."); }
    }
  }
  async function loadPrincipals(offset = 0) {
    setPrincipals(await actions.listPrincipals({ offset, limit: pageSize }));
    setPrincipalOffset(offset); setPrincipalsLoaded(true);
  }
  async function loadAssignments(offset = 0, principal = principalId, tenant = tenantId) {
    const rows = await actions.listAssignments(principal, tenant, { offset, limit: pageSize });
    setAssignments(rows); setAssignmentOffset(offset); setAssignmentsLoaded(true);
  }
  async function loadTokens(offset = 0) {
    if (!client) return;
    setTokens(await actions.listTokens(client.clientId, { offset, limit: pageSize }));
    setTokenOffset(offset); setTokensLoaded(true);
  }
  function resetClientContext() {
    setClientId(""); setClient(null); setKey(null); setTokens([]); setTokensLoaded(false); setTokenOffset(0);
  }
  function selectPrincipal(id: string, name = "") {
    if (id !== principalId) {
      setTenantId(""); setAssignments([]); setAssignmentsLoaded(false); setAssignmentOffset(0);
      resetClientContext();
    }
    setPrincipalId(id);
    setPrincipalName(name || (id === principalId ? principalName : principals.find(row => row.servicePrincipalId === id)?.displayName ?? ""));
  }
  function bindClient(id: string, record: IdentityServiceClientRecord | null) {
    if (record) selectPrincipal(record.servicePrincipalId);
    setClientId(id); setClient(record); setKey(null); setTokens([]); setTokensLoaded(false); setTokenOffset(0);
  }
  function principalDetails(row: IdentityServicePrincipalRecord) {
    selectPrincipal(row.servicePrincipalId, row.displayName);
    open({ kind: "details", title: row.displayName, description: "Non-human principal. Activation does not grant business permissions.",
      facts: [["Principal ID", row.servicePrincipalId], ["Application", row.applicationKey], ["Version", String(row.version)]],
      status: row.status, terminal: 4, manage: !!canManage.principals,
      transition: async next => {
        const updated = await actions.transitionPrincipal(row.servicePrincipalId, change(row, next));
        setPrincipals(previous => previous.map(item => item.servicePrincipalId === updated.servicePrincipalId ? updated : item));
      }, refresh: () => loadPrincipals(principalOffset) });
  }
  function clientDetails(row: IdentityServiceClientRecord) {
    open({ kind: "details", title: "Service client", description: "Registered against an approved deployment reservation.",
      facts: [["Client ID", row.clientId], ["Principal ID", row.servicePrincipalId], ["Registration", row.registrationId], ["Version", String(row.version)]],
      status: row.status, terminal: 4, manage: !!canManage.clients,
      transition: async next => { setClient(await actions.transitionClient(row.clientId, change(row, next))); }, refresh: async () => {} });
  }
  function keyDetails(row: IdentityServiceKeyRecord, selectedClient: IdentityServiceClientRecord) {
    open({ kind: "details", title: "Verification key", description: "Public signing-key metadata only.",
      facts: [["Client ID", selectedClient.clientId], ["Key ID", row.keyId], ["SHA-256", row.publicKeySha256], ["Not before", row.notBefore], ["Expires", row.expiresAt], ["Version", String(row.version)]],
      status: row.status, terminal: 3, manage: !!canManage.keys,
      transition: async next => { setKey(await actions.transitionKey(selectedClient.clientId, row.keyId, change(row, next))); }, refresh: async () => {} });
  }
  function assignmentDetails(row: IdentityServiceAssignmentRecord) {
    open({ kind: "details", title: "Policy assignment", description: "Exact published policy and resource boundary.",
      facts: [["Principal ID", row.servicePrincipalId], ["Tenant ID", row.tenantId], ["Policy", row.policyId], ["Policy version", String(row.policyVersion)], ["Security model", String(row.modelVersion)], ["Resource scope", row.resourceScopeId ?? "Tenant level"], ["Version", String(row.version)]],
      status: row.status, terminal: 3, manage: !!canManage.assignments,
      transition: async next => { const updated = await actions.transitionAssignment(row, next as IdentityServiceAssignmentStatus);
        setAssignments(previous => previous.map(item => item.assignmentId === updated.assignmentId ? updated : item)); },
      refresh: () => loadAssignments(assignmentOffset) });
  }
  function revoke(row: IdentityServiceTokenRecord, selectedClient: IdentityServiceClientRecord) {
    open({ kind: "confirm", title: "Revoke service token", description: "Permanently revoke this exact token. This cannot be undone.",
      facts: [["Client ID", selectedClient.clientId], ["Token ID", row.tokenId], ["Expires", row.expiresAt]],
      danger: true, mutate: async () => { await actions.revokeToken(selectedClient.clientId, row.tokenId); }, refresh: () => loadTokens(tokenOffset) });
  }

  async function submit(kind: EditorKind, data: FormData) {
    switch (kind) {
      case "principal":
        await committed(async () => {
          const row = await actions.registerPrincipal(text(data, "displayName"));
          selectPrincipal(row.servicePrincipalId, row.displayName);
          setSection("principals");
        }, () => loadPrincipals()); return;
      case "client-lookup": {
        const id = text(data, "clientId"), record = await actions.getClient(id);
        bindClient(id, record); setDrawer(null);
        setNotice(record ? "Registered client loaded." : "No registered client found for this ID. A reservation is not a registration.");
        return;
      }
      case "client-register":
        await committed(async () => {
          const id = text(data, "clientId");
          bindClient(id, await actions.registerClient(id));
        }); return;
      case "key-lookup":
        if (!client) return;
        { const record = await actions.getKey(client.clientId, text(data, "keyId")); setKey(record); setDrawer(null);
          setNotice(record ? "Verification key loaded." : "No key found for the selected client and key ID."); }
        return;
      case "key-register":
        if (!client) return;
        await committed(async () => { setKey(await actions.registerKey(client.clientId, {
          publicKeyDer: text(data, "publicDer"), notBefore: text(data, "notBefore"), expiresAt: text(data, "expiresAt"),
        })); }); return;
      case "scope": {
        const principal = text(data, "principalId"), tenant = text(data, "tenantId");
        const rows = await actions.listAssignments(principal, tenant, { offset: 0, limit: pageSize });
        selectPrincipal(principal); setTenantId(tenant); setAssignments(rows); setAssignmentsLoaded(true); setAssignmentOffset(0);
        setDrawer(null); return;
      }
      case "assignment":
        if (!principalId || !tenantId) return;
        await committed(async () => { await actions.registerAssignment(principalId, tenantId, {
          policyId: text(data, "policyId"), policyVersion: Number(text(data, "policyVersion")),
          modelVersion: Number(text(data, "modelVersion")), resourceScopeId: text(data, "resourceId") || null,
        }); }, () => loadAssignments()); return;
    }
  }

  function renderEditor(kind: EditorKind): { title: string; description: string; submitLabel: string; fields: ReactNode } {
    switch (kind) {
      case "principal": return { title: "Register service principal", description: "Create a pending non-human identity. No client, key or policy is created automatically.", submitLabel: "Register principal",
        fields: <Field label="Display name"><IdentityInput name="displayName" required maxLength={256} placeholder="e.g. Materialization Worker" disabled={busy} /></Field> };
      case "client-lookup": case "client-register": return { title: kind === "client-lookup" ? "Find service client" : "Register reserved client", description: "Use the exact logical client ID from the approved inventory. This cannot publish a new reservation.", submitLabel: kind === "client-lookup" ? "Load client" : "Register client",
        fields: <Field label="Reserved client ID"><IdentityInput name="clientId" defaultValue={clientId} required placeholder="svc-…" disabled={busy} /></Field> };
      case "key-lookup": return { title: "Find verification key", description: "Look up a public key on the selected registered client.", submitLabel: "Load key",
        fields: <><Facts rows={[["Client ID", client?.clientId ?? "Not selected"]]} /><Field label="Key ID"><IdentityInput name="keyId" defaultValue={key?.keyId ?? ""} required disabled={busy} /></Field></> };
      case "key-register": return { title: "Register public verification key", description: "Only public SPKI DER material is accepted. Never paste or upload a private signing key.", submitLabel: "Register public key",
        fields: <><Facts rows={[["Client ID", client?.clientId ?? "Not selected"]]} /><Field label="Base64 public key DER"><textarea className="gi-input" name="publicDer" required maxLength={1368} disabled={busy} spellCheck={false} /></Field>
          <div className="gi-service-form-grid"><Field label="Not before (UTC ISO 8601)"><IdentityInput name="notBefore" required placeholder="YYYY-MM-DDTHH:mm:ssZ" disabled={busy} /></Field><Field label="Expires at (UTC ISO 8601)"><IdentityInput name="expiresAt" required placeholder="YYYY-MM-DDTHH:mm:ssZ" disabled={busy} /></Field></div></> };
      case "scope": return { title: "Select assignment boundary", description: "Load retained assignments for an exact principal and tenant. This is a read, not a grant.", submitLabel: "Load assignments",
        fields: <><Field label="Principal ID"><IdentityInput name="principalId" defaultValue={principalId} required disabled={busy} /></Field><Field label="Target tenant ID"><IdentityInput name="tenantId" defaultValue={tenantId} required disabled={busy} /></Field></> };
      case "assignment": return { title: "Register policy assignment", description: "Bind an exact published policy version to the selected principal and tenant. Activation remains a separate operation.", submitLabel: "Register assignment",
        fields: <><Facts rows={[["Principal", principalName || principalId], ["Principal ID", principalId], ["Tenant ID", tenantId]]} /><Field label="Managed policy ID"><IdentityInput name="policyId" required disabled={busy} /></Field>
          <div className="gi-service-form-grid"><Field label="Published policy version"><IdentityInput name="policyVersion" type="number" min={1} step={1} required disabled={busy} /></Field><Field label="Security model version"><IdentityInput name="modelVersion" type="number" min={1} step={1} required disabled={busy} /></Field></div>
          <Field label="Exact resource scope ID (optional)" hint="Leave empty only when a tenant-level assignment is intended."><IdentityInput name="resourceId" disabled={busy} /></Field></> };
    }
  }

  const editor = drawer && drawer.kind !== "details" && drawer.kind !== "confirm" ? renderEditor(drawer.kind) : null;
  return <IdentityPageFrame title="Service identities" description="Govern machine identities, credentials and scoped access without exposing private signing material."
    actions={<><ServiceIdentityHelp section={section} showMandates={!!mandateActions} disabled={busy || drawer !== null} />{canManage.principals ? <IdentityButton variant="primary" disabled={busy} onClick={() => open({ kind: "principal" })}>+ New principal</IdentityButton> : null}</>}>
    <div className="gi-service-workspace">
      {error && !drawer ? <p className="gi-form-error gi-service-status" role="alert">{error}</p> : null}
      {notice ? <p className="gi-service-status" role="status">{notice}</p> : null}
      {busy && !drawer ? <p role="status">Working…</p> : null}
      <nav className="gi-service-nav" aria-label="Service identity sections">
        {sections.filter(item => item.key !== "mandates" || mandateActions).map(item => <IdentityButton key={item.key} disabled={busy} aria-pressed={section === item.key} onClick={() => { setSection(item.key); setNotice(""); setError(""); }}>{item.label}</IdentityButton>)}
      </nav>
      <div className="gi-service-context" aria-label="Selected service identity context">
        <div><small>Selected principal</small><strong>{principalName || (principalId ? "Principal selected" : "None selected")}</strong>{principalId ? <code>{principalId}</code> : null}</div>
        <div><small>Selected client</small><strong>{client ? client.clientId : clientId ? "Not registered" : "None selected"}</strong>{clientId && !client ? <code>{clientId}</code> : null}</div>
        <div><small>Assignment tenant</small><strong>{tenantId ? "Exact tenant selected" : "None selected"}</strong>{tenantId ? <code>{tenantId}</code> : null}</div>
      </div>

      {section === "principals" ? <IdentityPanel title="Service principals" description="Select a principal to inspect its lifecycle and establish the workspace context.">
        <Toolbar description={principalsLoaded ? `${principals.length} records on this page` : "Directory not loaded"}>
          <IdentityButton disabled={busy} onClick={() => void run(() => loadPrincipals())}>{principalsLoaded ? "Refresh" : "Load principals"}</IdentityButton>
        </Toolbar>
        {principals.length ? <IdentityTable caption="Service principals"><thead><tr><th scope="col">Display name</th><th scope="col">Principal ID</th><th scope="col">Status</th><th scope="col">Version</th><th scope="col">Actions</th></tr></thead>
          <tbody>{principals.map(row => <tr key={row.servicePrincipalId} data-selected={principalId === row.servicePrincipalId}>
            <td><strong>{row.displayName}</strong></td><td><code>{row.servicePrincipalId}</code></td><td><LifecycleStatus status={row.status} /></td><td>{row.version}</td>
            <td><IdentityButton disabled={busy} onClick={() => principalDetails(row)}>Open</IdentityButton></td></tr>)}</tbody></IdentityTable> :
          <IdentityEmptyState title={principalsLoaded ? "No service principals" : "Load the directory"} description={principalsLoaded ? "Register a principal to begin enrollment." : "Read the authoritative directory to see available identities."} />}
        {principalsLoaded ? <Pager offset={principalOffset} count={principals.length} busy={busy} load={offset => void run(() => loadPrincipals(offset))} /> : null}
      </IdentityPanel> : null}

      {section === "clients" ? <IdentityPanel title="Service clients" description="Registration requires a previously approved inventory reservation.">
        <Toolbar description="Inspect or register a client using its reserved ID.">
          <IdentityButton disabled={busy} onClick={() => open({ kind: "client-lookup" })}>Find client</IdentityButton>
          {canManage.clients ? <IdentityButton variant="primary" disabled={busy} onClick={() => open({ kind: "client-register" })}>+ Register reserved client</IdentityButton> : null}
        </Toolbar>
        {client ? <div className="gi-service-record"><div className="gi-service-toolbar"><h3>{client.clientId}</h3><LifecycleStatus status={client.status} /></div>
          <Facts rows={[["Principal ID", client.servicePrincipalId], ["Registration", client.registrationId], ["Version", String(client.version)]]} />
          <div className="gi-service-row-actions"><IdentityButton disabled={busy} onClick={() => clientDetails(client)}>Open details</IdentityButton><IdentityButton disabled={busy} onClick={() => setSection("keys")}>Verification keys</IdentityButton></div></div> :
          <IdentityEmptyState title="No registered client selected" description="The deployment inventory is not a list of registered clients. Find an exact reserved client ID first." />}
      </IdentityPanel> : null}

      {section === "keys" ? <IdentityPanel title="Public verification keys" description="Public SPKI DER only. Private signing material stays in the workload key store.">
        <Toolbar description={client ? "Selected registered client" : "Find a registered client first."}>
          <IdentityButton disabled={busy || !client} onClick={() => open({ kind: "key-lookup" })}>Find key</IdentityButton>
          {canManage.keys ? <IdentityButton variant="primary" disabled={busy || !client} onClick={() => open({ kind: "key-register" })}>+ Register public key</IdentityButton> : null}
        </Toolbar>
        {key && client ? <div className="gi-service-record"><div className="gi-service-toolbar"><h3>Verification key</h3><LifecycleStatus status={key.status} terminal={3} /></div>
          <Facts rows={[["Key ID", key.keyId], ["Public SHA-256", key.publicKeySha256], ["Not before", key.notBefore], ["Expires", key.expiresAt]]} />
          <div className="gi-service-row-actions"><IdentityButton disabled={busy} onClick={() => keyDetails(key, client)}>Open details</IdentityButton></div></div> :
          <IdentityEmptyState title="No verification key selected" description="Look up a key on the selected registered client. No private key is exposed." />}
      </IdentityPanel> : null}

      {section === "assignments" ? <IdentityPanel title="Policy assignments" description="Published policy versions, exact tenant and optional resource scope. Registration is not activation.">
        <Toolbar description={assignmentsLoaded ? `${assignments.length} records on this page` : "Select an exact assignment boundary."}>
          <IdentityButton disabled={busy} onClick={() => open({ kind: "scope" })}>Select boundary</IdentityButton>
          <IdentityButton disabled={busy || !principalId || !tenantId} onClick={() => void run(() => loadAssignments())}>Refresh</IdentityButton>
          {canManage.assignments ? <IdentityButton variant="primary" disabled={busy || !assignmentsLoaded || !principalId || !tenantId} onClick={() => open({ kind: "assignment" })}>+ Register assignment</IdentityButton> : null}
        </Toolbar>
        {assignments.length ? <IdentityTable caption="Retained policy assignments"><thead><tr><th scope="col">Policy</th><th scope="col">Resource scope</th><th scope="col">Status</th><th scope="col">Version</th><th scope="col">Actions</th></tr></thead>
          <tbody>{assignments.map(row => <tr key={row.assignmentId}><td><code>{row.policyId}</code><div className="gi-muted">Policy v{row.policyVersion} / model {row.modelVersion}</div></td><td>{row.resourceScopeId ?? "Tenant level"}</td><td><LifecycleStatus status={row.status} terminal={3} /></td><td>{row.version}</td><td><IdentityButton disabled={busy} onClick={() => assignmentDetails(row)}>Open</IdentityButton></td></tr>)}</tbody></IdentityTable> :
          <IdentityEmptyState title={assignmentsLoaded ? "No assignments for this boundary" : "No assignment boundary loaded"} description="Each assignment must be explicitly registered and separately activated." />}
        {assignmentsLoaded ? <Pager offset={assignmentOffset} count={assignments.length} busy={busy} load={offset => void run(() => loadAssignments(offset))} /> : null}
      </IdentityPanel> : null}

      {section === "tokens" ? <IdentityPanel title="Service access tokens" description="Retained identifier-only metadata. Not revoked does not establish current eligibility.">
        <Toolbar description={client ? "Selected registered client" : "Find a registered client first."}><IdentityButton disabled={busy || !client} onClick={() => void run(() => loadTokens())}>{tokensLoaded ? "Refresh" : "Load tokens"}</IdentityButton></Toolbar>
        {tokens.length && client ? <IdentityTable caption="Retained access tokens"><thead><tr><th scope="col">Token ID</th><th scope="col">Issued</th><th scope="col">Expires</th><th scope="col">Revocation</th><th scope="col">Actions</th></tr></thead>
          <tbody>{tokens.map(row => <tr key={row.tokenId}><td><code>{row.tokenId}</code></td><td>{row.issuedAt}</td><td>{row.expiresAt}</td><td>{row.revokedAt ?? "Not revoked"}</td><td>{canManage.tokens && row.revokedAt === null ? <IdentityButton variant="danger" disabled={busy} onClick={() => revoke(row, client)}>Revoke</IdentityButton> : null}</td></tr>)}</tbody></IdentityTable> :
          <IdentityEmptyState title={tokensLoaded ? "No retained tokens" : "No tokens loaded"} description="Token contents are never displayed." />}
        {tokensLoaded ? <Pager offset={tokenOffset} count={tokens.length} busy={busy} load={offset => void run(() => loadTokens(offset))} /> : null}
      </IdentityPanel> : null}

      {section === "mandates" && mandateActions ? <ServiceOperationMandates key={principalId || "all"} actions={mandateActions}
        principalId={principalId || null} canManage={canManageMandates} governance={mandateGovernance} /> : null}
      <div className="gi-service-note"><strong>Governed enrollment:</strong> principal → reserved client → public verification key → explicit policy assignment. Each lifecycle transition is independent. Registration and activation never bypass backend authorization.</div>

      {drawer ? <IdentityDrawer key={drawer.kind} open title={editor?.title ?? (drawer.kind === "details" || drawer.kind === "confirm" ? drawer.title : "Service identity")}
        description={editor?.description ?? (drawer.kind === "details" || drawer.kind === "confirm" ? drawer.description : "")} busy={busy} onClose={close}
        footer={<><IdentityButton disabled={busy} onClick={close}>{drawer.kind === "details" ? "Close" : "Cancel"}</IdentityButton>
          {editor ? <IdentityButton type="submit" form={formId} variant="primary" disabled={busy}>{busy ? "Working…" : editor.submitLabel}</IdentityButton> : null}
          {drawer.kind === "confirm" ? <IdentityButton variant={drawer.danger ? "danger" : "primary"} disabled={busy} onClick={() => void run(() => committed(drawer.mutate, drawer.refresh))}>{busy ? "Working…" : "Confirm transition"}</IdentityButton> : null}</>}>
        {error ? <p className="gi-form-error" role="alert">{error}</p> : null}
        {busy ? <p role="status">Working…</p> : null}
        {editor && drawer.kind !== "details" && drawer.kind !== "confirm" ? <form key={drawer.kind} id={formId} className="gi-form" onSubmit={event => { event.preventDefault(); const data = new FormData(event.currentTarget); void run(() => submit(drawer.kind, data)); }}>{editor.fields}</form> : null}
        {drawer.kind === "details" ? <><LifecycleStatus status={drawer.status} terminal={drawer.terminal} /><Facts rows={drawer.facts} />
          {drawer.manage ? <IdentityPanel title="Lifecycle actions" description="Each action requires explicit confirmation.">
            <div className="gi-service-row-actions">{transitions(drawer.status, drawer.terminal).map(next => <IdentityButton key={next} disabled={busy} variant={next === drawer.terminal ? "danger" : "secondary"} onClick={() => open({
              kind: "confirm", title: transitionLabel(next, drawer.terminal), description: next === drawer.terminal ? "This terminal transition cannot be undone." : "Confirm the exact lifecycle transition. Existing policy and scope checks remain authoritative.",
              facts: drawer.facts, danger: next === drawer.terminal, mutate: () => drawer.transition(next), refresh: drawer.refresh,
            })}>{transitionLabel(next, drawer.terminal)}</IdentityButton>)}</div>
          </IdentityPanel> : null}</> : null}
        {drawer.kind === "confirm" ? <Facts rows={drawer.facts} /> : null}
      </IdentityDrawer> : null}
    </div>
  </IdentityPageFrame>;
}
