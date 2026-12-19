# TypeScript machine checks over isolated HTTPS

Use Node 24 and the GI09A launcher with -Sdk and the trusted -RbacReferenceDirectory. This selects a dedicated test including the baseline and registry recovery. It uses the SDK source in this checkout with no package installation.

After recovery the fixture signs one fresh assertion and sends it to Node over standard input with the ephemeral certificate and independent target expectations. The private key stays in the test process. The SDK issues a new token over loopback HTTPS. The request adapter uses the supplied certificate as its trust anchor with IP verification. It accepts only the fixture origin. No token or assertion is included in arguments or files.

The SDK must verify A submit as Exact and B map as Tenant. B submit after parent revocation and C map without enrollment must both return 403. The transport must observe exactly five requests including issuance. The child returns only token and audit identifiers. The parent verifies both admissions in PostgreSQL, checks the global admission count increased by two and checks the original token separately.

This qualification covers V2 machine checks. Cross-application testing, human administration over HTTPS and comparative load testing remain open.
