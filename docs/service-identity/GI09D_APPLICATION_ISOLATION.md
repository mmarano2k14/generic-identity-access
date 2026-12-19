# Application isolation for tenant mandates

Run the HTTPS qualification launcher with -Applications and the trusted -RbacReferenceDirectory. This case is independent of -Sdk and -Recovery. It creates two loopback hosts using one generated database, one Identity scope and the same two tenants. Both applications exercise the baseline scenario with separate client inventories, keys, principals, policies and resources. Their operation names and external business identifiers deliberately match.

Each application must admit its own inherited submit request on B before and after the crossed calls. Each receives a valid token from the other application on a known local route (401), a foreign policy with its local resource (403) and a foreign resource with its local policy (403). Both directions run concurrently. The global count of allowed events must remain unchanged through all six refusals. The two subsequent positive controls must increase it by exactly two.

While the first host is still running the second revokes its submit parent. Its own B loses access while the first B keeps its inherited admission. The first host checks again after the second stops. Positive responses are checked against the prepared application, principal, scope, client and manifest. Audit identifiers are matched to the issuing token and application in PostgreSQL.

The experiment covers separate application hosts sharing storage. It does not assert mixed client routing within one host. Human administration remains a fixture. Resource relocation, human HTTPS administration and comparative load measurements remain open.
