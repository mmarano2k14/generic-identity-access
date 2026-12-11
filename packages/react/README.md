# @generic-identity/react

Reusable React presentation boundary for Generic Identity.

## Public surface

The package provides providers, authorization-aware UX helpers, semantic UI primitives, theme hooks and categorized shared administration views.

Current functional categories include:

```text
account
directory
organizations
access-control
application-security
security-operations
```

Application Security exports reusable views for registered security models, model details, capability catalogs, scope types and effective administration context, plus presentation-only forms for manifest and scope-type registration.

Security Operations exports reusable MFA, session-revocation and security-audit presentation components. Privileged server actions remain consumer-owned.

## Dependency direction

```text
@generic-identity/contracts
          ↑
@generic-identity/auth
          ↑
@generic-identity/react
```

React and React DOM are peer dependencies. The package does not depend on Next.js.

## Theme contract

Consumers may import the default theme and override documented `--gi-*` custom properties, stable `gi-*` classes and `data-gi-*` hooks. Optional visual overrides are available for Button, Input, Panel and Table rendering.

Visual overrides may replace presentation only. They never own authentication, authorization, sessions, MFA, policy evaluation, TRN semantics or access-context behavior.

## Page ownership

Shared pages receive already-authorized data and consumer-supplied actions. They do not own application routes, middleware, credential persistence, backend mutations, database access, RBAC decisions, navigation or product branding.

`RequireCapability` remains an UX gate only. Protected operations must always be authorized again on the server.


## Service Identity workspace and modal drawer

`IdentityDrawer` is a reusable, controlled, right-side native dialog. Import it from `@generic-identity/react/components` or the package root, and import `@generic-identity/react/theme.css`. Supply `open`, `title`, `onClose`, children, and optionally description, busy state and footer actions. It keeps the theme inherited from the consuming page, traps focus through native modality, supports Escape when idle, restores focus on close and uses an independently scrolling body. Footer buttons may submit an associated native form using its form ID. Do not put credentials in drawer props.

The shared `ServiceIdentityAdministrationPage` presents one section at a time, keeps principal/client/tenant context visible, and moves all data-entry and lifecycle confirmation into the drawer. Hosts may supply an authenticated `initialPrincipals` page (offset 0, limit 50) to avoid an extra initial browser request. Existing authenticated action callbacks, server authorization and optimistic concurrency coordinates are unchanged. Reserved clients and public keys are exact-ID lookups because the current contract does not provide their inventory lists. Client and assignment context is reset when the selected principal changes. No automatic activation, grant creation, or token issuance is performed.

UI refactor source published; package typecheck, consuming application build and real browser keyboard/drawer interaction remain local acceptance gates.


### Contextual Service Identity help

The Service Identity workspace includes a read-only Help button available to every authorized page reader. It opens the existing IdentityDrawer with a five-step enrollment guide, highlights the current section, and offers optional expandable notes for RSA key format, a protected-key OpenSSL example, troubleshooting and key rotation. No action callbacks, deployment coordinates or credentials are passed to the help component. The guide is shared across consumers and does not change authorization, inventory or service lifecycle state. Browser acceptance and local typecheck remain pending for this UI-only increment.
