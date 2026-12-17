"use client";

import { useState } from "react";
import { IdentityButton, IdentityDrawer } from "../components/index";

export type ServiceIdentityHelpSection = "principals" | "clients" | "keys" | "assignments" | "tokens" | "mandates";

const steps: readonly { section: ServiceIdentityHelpSection; title: string; instruction: string; result: string }[] = [
  { section: "principals", title: "Create a service principal",
    instruction: "Choose New principal, enter a workload name, register it, then Open → Activate → Confirm transition.",
    result: "An active non-human identity. Retain its Principal ID." },
  { section: "clients", title: "Register the reserved client",
    instruction: "Have the deployment administrator publish an inventory reservation for that principal and application. In Service clients, register the exact reserved svc-… ID, then activate it.",
    result: "An active client linked to the principal. Registration does not create inventory reservations." },
  { section: "keys", title: "Register a public RSA key",
    instruction: "Generate a key pair in the workload's protected key store. Select the active client, register its Base64 SPKI DER public key and UTC validity dates, then activate the key.",
    result: "An active verification key. Retain its Key ID and verify the public SHA-256 fingerprint." },
  { section: "assignments", title: "Assign the exact business policy",
    instruction: "In Policy assignments, select the principal and tenant. Register the published policy ID, policy version, security model version and exact ResourceScope ID when required. Review and activate the assignment.",
    result: "An explicit scoped assignment. Do not omit a resource scope to widen access." },
  { section: "tokens", title: "Authenticate and inspect tokens",
    instruction: "From the trusted workload, sign a fresh RS256 assertion with the private key and exchange it over HTTPS. Use Access tokens to inspect retained token metadata or explicitly revoke a token.",
    result: "A short-lived service token. Authentication alone does not authorize a business operation." },
];

/** Read-only tutorial content; independent of deployment records and action callbacks. */
export function ServiceIdentityHelpContent({ section, showMandates = false }: { readonly section: ServiceIdentityHelpSection; readonly showMandates?: boolean }) {
  const displayedSteps = showMandates || section==="mandates" ? [...steps, { section:"mandates" as const, title:"Review operation mandates",
    instruction:"Select the principal and open Operation mandates. Review the deployed template, target and lifetime, then import its exact baseline. Use Renew to select calendar months, a local date and time or permanent validity. Review the UTC expiry and update pinned consumers. Revocation is terminal.",
    result:"A retained current head, not a permission grant. Standing mandates remain current until revoked; machine authorization is still required." }] : steps;
  return <div className="gi-service-help">
    <div className="gi-service-help-intro">
      <p>Give a worker, agent or integration its own identity without a human login or shared password.</p>
      <div className="gi-service-help-flow" aria-label="Authentication flow">
        <span>Private key signs</span><span aria-hidden="true">→</span>
        <span>Identity verifies</span><span aria-hidden="true">→</span>
        <span>Service token</span>
      </div>
    </div>
    <ol className="gi-service-help-steps" aria-label="Enrollment steps">
      {displayedSteps.map((step, index) => <li key={step.section} data-current={step.section === section}>
        <span className="gi-service-help-number" aria-hidden="true">{index + 1}</span>
        <div className="gi-service-help-step">
          <h3>{step.title}</h3>
          {step.section === section ? <span className="gi-service-help-current">Current section</span> : null}
          <p>{step.instruction}</p>
          <p className="gi-service-help-result">{step.result}</p>
        </div>
      </li>)}
    </ol>
    <div className="gi-service-note"><strong>Keep the boundaries separate.</strong> The RSA private key signs assertions; the public key verifies them. The HTTPS certificate protects transport. Active identity and key status do not grant business permissions.</div>
    <details className="gi-service-help-details">
      <summary>RSA key format and example</summary>
      <p>Accepted RSA sizes: 2048, 3072 or 4096 bits, public exponent 65537. Use RS256 and canonical SPKI DER, not an SSH key or a private PEM. Enter explicit UTC validity timestamps.</p>
      <p>Optional OpenSSL example (run only in the workload's protected local key directory; keep the private key encrypted and restrict access):</p>
      <pre><code>{[
        "openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -aes-256-cbc -out private.pem",
        "openssl pkey -in private.pem -pubout -outform DER -out public.der",
        "openssl base64 -A -in public.der",
      ].join("\n")}</code></pre>
      <p>Only paste the last command's public Base64 output into Register public key. Use your approved key-store procedure instead where available.</p>
    </details>
    <details className="gi-service-help-details">
      <summary>Common problems and key rotation</summary>
      <p><strong>Client not found:</strong> confirm the approved reservation and the active principal. <strong>403:</strong> verify the exact authority, policy and scope. <strong>Signature rejected:</strong> check the key ID, fingerprint, validity and issuer. <strong>Uncertain write:</strong> refresh authoritative state before retrying.</p>
      <p>To rotate a key, register and activate a new public key, verify the workload with its new private key, then revoke the previous key when safe. Never expose private keys, signed assertions or bearer tokens in this UI.</p>
    </details>
  </div>;
}

/** Contextual help reuses the shared modal drawer and never invokes identity operations. */
export function ServiceIdentityHelp({ section, disabled = false, showMandates = false }: { readonly section: ServiceIdentityHelpSection; readonly disabled?: boolean; readonly showMandates?: boolean }) {
  const [open, setOpen] = useState(false);
  return <>
    <IdentityButton disabled={disabled} aria-haspopup="dialog" aria-expanded={open} onClick={() => setOpen(true)}>
      <span className="gi-service-help-icon" aria-hidden="true">?</span> Help
    </IdentityButton>
    {open ? <IdentityDrawer open title="Service identities · Quick guide"
      description="Register and govern a machine identity."
      onClose={() => setOpen(false)}
      footer={<IdentityButton variant="primary" onClick={() => setOpen(false)}>Got it</IdentityButton>}>
      <ServiceIdentityHelpContent section={section} showMandates={showMandates} />
    </IdentityDrawer> : null}
  </>;
}
