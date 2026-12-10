# SI-03c3 — Trusted service authentication composition (unreleased candidate)

**Date:** 2026-12-10  
**Status:** SI-03c3 ALL GREEN reported by operator. SI-03d1 token profile candidate delivered; new qualification pending. No production endpoint or token issuance enabled.

## Trust boundary

The internal composition accepts only a canonical registered client ID and a signed assertion. It accepts no caller-supplied application, identity scope, database destination, registration state, verification key or authority. An independently trusted issuer, inventory revision and fingerprint must match the immutable inventory snapshot at construction. The existing human-client registry collision check is retained.

The header key identifier is an untrusted lookup hint only. The service resolves the client from the pinned registry, resolves its database route once, and loads the exact service principal, confidential client and public key on that same immutable route. It rejects absent or inactive records, and treats inconsistent identity coordinates or invalid observed versions as technical failures.

The existing RS256 verifier independently validates the signed header, exact issuer/subject and authorization server audience, bounded lifetime, canonical identifier and registered public key/fingerprint. It receives no alternate key URL or request-controlled database location.

## Admission and time

Only a verified proof becomes a server-side replay reservation. The reservation carries the exact observed versions, bound key fingerprint, assertion identifier and signed validity interval. The PostgreSQL replay store independently rechecks lifecycle, versions, key pin and validity under its existing locking and atomic consumption transaction.

The signed not-before instant is now preserved through verification and checked with the database clock at admission and immediately before commit. An omitted not-before claim defaults to the assertion's issued-at instant. No SQL migration is changed. After a confirmed successful consumption, the composition checks cancellation and local validity again. A delayed response, local clock regression or cancellation may withhold admission while leaving the durable receipt consumed. An exception or uncertain commit cannot create admission.

The result is an internal typed ServiceAuthenticationAdmission, containing the trusted route, non-human placement, issuer/inventory pin, assertion/key identifiers, observed directory versions and validity metadata. Its string representation contains no credential. The result is evidence of an operation's admission, not a token, user session, permission or continuing grant. It must not be serialized into a public contract or treated as reusable authority. Future issuance and resource admission must implement their own fresh state and lifetime checks.

## Qualification

- 32 focused composition cases cover trusted configuration, malformed/unknown identities, signature and claims, missing/inactive directory records, provenance errors, one-route binding, exact observed versions, failed replay consumption, technical failure, clock validity and cancellation.
- Four additional replay contract cases validate the signed not-before interval; the existing replay contract suite now contains 19 cases. Existing proof verification cases now assert propagated not-before.
- The staged scratch native scenario signs real assertions with generated test-only RSA keys and composes the existing directory and replay providers. Twelve concurrent attempts across two service instances must produce exactly one admission. Further cases cover invalid signatures/audience, durable replay exclusion across new instances and key rotation, a deliberately advanced application clock, a deterministic suspension between proof and consumption, simulated response loss after a real committed receipt, and key revocation.
- The existing runner checks the single complete native test, exactly 19 replay contract cases, exactly 32 authentication composition cases and the full ordinary regression suite. These new checks are pending local execution; no result is claimed from source inspection.

## Remaining gates

SI-03d: typed service access-token issuance, separate validation profile, audience/lifetime and current-state verification. SI-04: service-specific RBAC and mandate boundaries. SI-05: SDK and administrative integration. SI-06: consumer integration and native worker qualification.

This increment does not enable production DI, an HTTP token endpoint, access-token issuance, a public SDK surface or operational migrations. Human OIDC remains unchanged. Coordinated inventory/route activation across deployed instances, multi-physical-database handover, actual transport or database commit fault injection, bounded receipt retention and operational rollout remain open. The native response-loss test is a controlled simulation after a real commit, not an induced network failure.

## SI-03d1 follow-up

The next service access-token increment establishes an isolated opaque token candidate profile. See [Service access-token profile](SERVICE_ACCESS_TOKEN_PROFILE.md). The preceding qualification section records the earlier native gate. Token persistence, committed issuance, full online validation and operational activation remain open.
