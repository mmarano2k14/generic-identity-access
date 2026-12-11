# OrganisationProfile Retirement

**Status:** Retired

The former `OrganisationProfile` bounded context is no longer part of Generic Identity.

Generic Identity continues to own:

```text
IdentityScope
Tenant
User
TenantMembership
Organization
OrganizationMembership
Authentication
Authorization
Groups / Managed Policies / ResourceScopes
Application Security
MFA / Sessions / Security Audit
```

Business-platform concerns are external:

```text
Business
BusinessMembership
BusinessProfile
Domain Registry
Business Domains
```

## PostgreSQL

The physical PostgreSQL database may continue to be shared by Generic Identity and consuming platforms, but schema ownership is separate.

The retired schema is:

```text
organisation_profile
```

Inspect it before disposal:

```powershell
.\scripts\retirement\inspect-organisation-profile-schema.ps1
```

After any required backup/export:

```powershell
.\scripts\retirement\drop-organisation-profile-schema.ps1 -ConfirmRetirement
```

The script drops **only** `organisation_profile`.

It does not drop:

```text
identity_access
organization_directory
```

and it does not create or manage any business-platform schema.

## Historical audit identifiers

Security Audit event IDs `79..91` remain reserved so existing historical rows cannot be reinterpreted through numeric reuse.

No active API or SDK surface emits OrganisationProfile events after retirement.
