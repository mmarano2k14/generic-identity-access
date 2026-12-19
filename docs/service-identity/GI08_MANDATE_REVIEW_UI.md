# Tenant mandate review in Operation mandates

The existing ServiceIdentityAdministrationPage still accepts mandateActions and canManageMandates. The new optional mandateGovernance property adds a tenant section above the direct directory. Omitting it preserves the previous view and causes no plan requests.

The host supplies a non-secret contextKey, a list of authorized prepared plan labels and IdentityMandatePlanTarget objects, optional resourceNames keyed by resource ID, and authenticated preview and approve callbacks. Rotate contextKey on session, route, permission or inventory changes. Prepare callbacks on the trusted server with bindServiceMandateGovernance. Only expose safe server actions to the view. Never put credentials in component props. Validate access and re-resolve prepared targets on the server even if the browser hides a control.

The UI displays the selected tenant, principal and client registration. Each page contains at most 25 resource and operation pairs with server-reported paths, exceptions, parent version, validity and expected revision. Counts refer to candidate paths. They do not grant execution or replace the live authorization check.

Approval requires write controls, the approve callback and explicit confirmation. On conflict refresh the plan and confirm again. On an uncertain result reconcile the registry and audit history before refreshing the host context. No automatic retry. Preserve the SDK HTTP status for conflicts and denials when adapting server actions. Unclassified errors are treated as uncertain.

## Qualification

Run `./scripts/service-identity/qualify-mandate-ui.ps1` with Node 24. It runs the SDK checks and the UI state tests from source without installing packages. This command does not start a browser, service or database.

A separate local Chromium smoke check used synthetic callbacks with React 19. It covered the unchanged direct view, principal filtering, read-only rendering, pagination across 26 resources, explicit confirmation, disabled controls during approval and context reset. Live HTTPS and deployment remain outside this qualification.
