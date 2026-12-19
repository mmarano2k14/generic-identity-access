# Human review over disposable HTTPS

Run the existing mandate HTTPS launcher with -Administration and the trusted RBAC directory. The switch selects one isolated xUnit scenario. The launcher verifies its TRX result and removes the disposable database container before reporting success.

Two test users receive generated credentials and separate application-scoped grants. The reader can preview. The approver can preview and write. Both log in through loopback test routes backed by LocalAuthenticationService, PostgreSQL password and session stores, and an isolated directory locator. The login and logout wrappers are specific to the test host. No browser, production login controller, MFA or external identity provider is qualified here.

The existing review routes use the local session resolver, route-bound human authorization and the external RBAC adapter. The plan targets a service exclusion on F. The reader must see the same six removals as the approver and receive 403 on a write. A changed digest must give 409. All six inherited checks still succeed before approval. A correct approval must succeed once. Replaying it must give 409. F then loses all six admissions while direct A and inherited B controls remain available. The revoked session must receive 401 on preview and approval. The transactional audit must identify the approver and the exact session. The plan carries no execution authority.

Setup and independent baseline changes retain fixture actors. The tested exclusion is submitted through the human review API. No deployed application, demo account or real company is involved.
