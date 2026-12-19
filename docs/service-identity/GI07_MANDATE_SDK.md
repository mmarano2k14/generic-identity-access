# Service mandate SDK contracts

The TypeScript serviceIdentity client now exposes two explicit check methods. The generic auth facade returns the same client. No package is published or installed. The existing administration binding remains unchanged.

## Machine checks

Supply the server-held IdentityIssuedServiceToken and coordinates pinned by the trusted host. Never derive expected values from the response. Keep credentials outside the view, logs and evidence files.

- checkExactMandate uses the V1 ID and version route. It rejects effective policy coordinates and V2 responses.
- checkEffectiveMandate uses the V2 policy and resource route. Pin the selected source (Tenant or Exact), expected mandate identity and version, resource version, manifest, actor, operation and business. An inherited proof needs positive parent and membership revisions and no direct revision. An exact proof needs a direct revision. A failed check never tries a second route.
- Each invocation sends a single HTTPS POST without a body. Checks bind the issued token ID, token expiry and concrete target. The SDK allows five seconds of clock skew around the request and checks expiry at receipt. Keep clocks synchronized. Unknown fields and missing nullable fields fail closed.
- A proof represents one evaluation. Request another check before the next sensitive effect. Never reuse a preview as an admission. A V1-only server returning 404 requires explicit host configuration review.

## Human governance

Use bindServiceMandateGovernance(client, context) in a trusted server action. Supply a prepared plan target including the tenant, principal, client registration, stream and action. Show the complete result of preview(target). Pass the reviewed review object to approve(review) only after human confirmation. The request body contains only expectedDigest. A 409 requires a new preview. If an approval outcome is uncertain, inspect the registry first. Do not retry automatically.

## Offline qualification

Run Node 24 from the existing checkout.

```powershell
node --test .\scripts\service-identity\gi01-compatibility.test.mjs .\scripts\service-identity\qualify-mandate-sdk.mjs
```

The source runner resolves only the local SDK and auth facade and avoids stale dist files. The compiled client suite also includes the new cases. Both use synthetic check responses. A live mixed-version host test remains part of isolated physical qualification. No change to VERIDYRA or active hosts.
