# Machine authorization recovery over HTTPS

Run the GI09A launcher with -Recovery and the same trusted -RbacReferenceDirectory. The switch selects one dedicated xUnit test. A passing baseline test alone cannot satisfy the recovery filter or the TRX check.

The test first executes the full GI09A sequence. It then stops Kestrel and constructs another HTTPS host, token service, authorization gate, policy bindings and resolver in the same process. It keeps the database, fixture configuration, signing material and external RBAC adapter. There is no new token exchange. The second host must honor the existing revocation and the disabled and reactivated resource.

Each burst sends eight concurrent checks. Four must receive fresh persisted admissions and four must be denied, including a sibling client and a foreign tenant target. The test temporarily renames the governance event table in the generated PostgreSQL database between bursts. Both a direct and an inherited request must return HTTP 503 with only the generic error and no increase in the total allowed event count. The test restores the table in a finally block. The second burst must add exactly four admissions. The final audit query checks all returned admission IDs.

This exercises host reconstruction and loss of one registry relation, not process death or a complete PostgreSQL outage. Human administration still uses a fixture. Cross-application coverage, live SDK and human administration transport, and the 1/10/100/1000 comparative measurements remain separate work. No application host, live registration or business data is changed.
