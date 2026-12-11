-- HF5.31.12b2b2i1: isolated qualification candidate, NOT an embedded migration.
-- Deployment-owned scope and append-only lifecycle metadata, never a permission.
-- Import only an explicitly reviewed active configuration baseline. Its version
-- may be >1: history before import is not manufactured.
CREATE TABLE identity_access.service_operation_mandate_events
(
    identity_scope_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    mandate_id uuid NOT NULL,
    revision bigint NOT NULL,
    mandate_version integer NOT NULL,
    event_kind varchar(16) NOT NULL,
    service_principal_id uuid NOT NULL,
    client_registration_id uuid NOT NULL,
    operation_key varchar(64) NOT NULL,
    model_version integer NOT NULL,
    manifest_sha256 char(64) NOT NULL,
    tenant_id uuid NOT NULL,
    resource_scope_id uuid NOT NULL,
    scope_type_key varchar(64) NOT NULL,
    external_resource_id varchar(200) NOT NULL,
    not_before timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    CONSTRAINT pk_service_operation_mandate_events PRIMARY KEY
        (identity_scope_id, application_key, mandate_id, revision),
    CONSTRAINT fk_service_mandate_client FOREIGN KEY
        (identity_scope_id, application_key, service_principal_id, client_registration_id)
        REFERENCES identity_access.service_client_registrations
        (identity_scope_id, application_key, service_principal_id, client_registration_id) ON DELETE RESTRICT,
    CONSTRAINT fk_service_mandate_model FOREIGN KEY
        (identity_scope_id, application_key, model_version)
        REFERENCES identity_access.application_security_model_registrations
        (identity_scope_id, application_key, model_version) ON DELETE RESTRICT,
    CONSTRAINT fk_service_mandate_resource FOREIGN KEY
        (identity_scope_id, tenant_id, application_key, resource_scope_id)
        REFERENCES identity_access.resource_scopes
        (identity_scope_id, tenant_id, application_key, resource_scope_id) ON DELETE RESTRICT,
    CONSTRAINT ck_service_mandate_identity CHECK
        (mandate_id <> '00000000-0000-0000-0000-000000000000'::uuid
         AND revision > 0 AND mandate_version > 0 AND model_version > 0),
    CONSTRAINT ck_service_mandate_kind CHECK
        (event_kind IN ('imported', 'activated', 'revoked')
         AND ((revision = 1) = (event_kind = 'imported'))),
    CONSTRAINT ck_service_mandate_operation CHECK
        (operation_key ~ '^[a-z][a-z0-9-]{0,63}$'
         AND scope_type_key ~ '^[a-z][a-z0-9-]{0,63}$'
         AND manifest_sha256 ~ '^[0-9a-f]{64}$'
         AND length(external_resource_id) > 0
         AND external_resource_id = btrim(external_resource_id)
         AND external_resource_id !~ '[[:cntrl:]]'),
    CONSTRAINT ck_service_mandate_interval CHECK
        (isfinite(not_before) AND isfinite(expires_at)
         AND expires_at > not_before AND expires_at - not_before <= interval '24 hours')
);

CREATE UNIQUE INDEX uq_service_mandate_activation_version
    ON identity_access.service_operation_mandate_events
       (identity_scope_id, application_key, mandate_id, mandate_version)
    WHERE event_kind IN ('imported', 'activated');

CREATE UNIQUE INDEX uq_service_mandate_terminal_revocation
    ON identity_access.service_operation_mandate_events
       (identity_scope_id, application_key, mandate_id)
    WHERE event_kind = 'revoked';

CREATE FUNCTION identity_access.guard_service_operation_mandate_event()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    previous identity_access.service_operation_mandate_events%ROWTYPE;
    db_now timestamptz;
BEGIN
    IF TG_OP <> 'INSERT' THEN
        RAISE EXCEPTION USING ERRCODE = '55000', MESSAGE = 'Service operation mandate history is append-only';
    END IF;

    db_now := clock_timestamp();
    NEW.recorded_at := db_now;
    SELECT * INTO previous
    FROM identity_access.service_operation_mandate_events
    WHERE identity_scope_id = NEW.identity_scope_id AND application_key = NEW.application_key
      AND mandate_id = NEW.mandate_id
    ORDER BY revision DESC LIMIT 1;

    IF NOT FOUND THEN
        IF NEW.revision <> 1 OR NEW.event_kind <> 'imported' THEN
            RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'An explicit reviewed baseline import is required';
        END IF;
    ELSE
        -- Concurrent writers must append the same next revision. The primary key
        -- makes exactly one commit possible; a stale snapshot cannot skip a revision.
        IF previous.event_kind = 'revoked'
           OR NEW.revision <> previous.revision + 1
           OR ROW(NEW.service_principal_id, NEW.client_registration_id, NEW.operation_key,
                  NEW.model_version, NEW.manifest_sha256, NEW.tenant_id, NEW.resource_scope_id,
                  NEW.scope_type_key, NEW.external_resource_id)
              IS DISTINCT FROM
              ROW(previous.service_principal_id, previous.client_registration_id, previous.operation_key,
                  previous.model_version, previous.manifest_sha256, previous.tenant_id, previous.resource_scope_id,
                  previous.scope_type_key, previous.external_resource_id) THEN
            RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Stale, terminal or changed mandate coordinates';
        END IF;

        IF NEW.event_kind = 'revoked' THEN
            IF NEW.mandate_version <> previous.mandate_version
               OR NEW.not_before <> previous.not_before OR NEW.expires_at <> previous.expires_at THEN
                RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Revocation must preserve the exact current version';
            END IF;
            -- Revocation remains available when an authority parent is disabled.
            RETURN NEW;
        END IF;

        IF NEW.event_kind <> 'activated'
           OR previous.mandate_version = 2147483647
           OR NEW.mandate_version::bigint <> previous.mandate_version::bigint + 1
           OR previous.expires_at > db_now
           OR NEW.not_before < previous.expires_at
           OR NEW.not_before < db_now - interval '60 seconds'
           OR NEW.not_before > db_now
           OR NEW.expires_at <= db_now THEN
            RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Successor must be explicit, current, monotonic and follow natural expiry';
        END IF;
    END IF;

    -- These are durable parent/provenance checks, not service authorization.
    -- Hold the referenced active parent rows through the append transaction.
    PERFORM 1 FROM identity_access.service_principals
        WHERE identity_scope_id = NEW.identity_scope_id AND application_key = NEW.application_key
          AND service_principal_id = NEW.service_principal_id AND status = 2 FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Mandate requires an active principal';
    END IF;

    PERFORM 1 FROM identity_access.service_client_registrations
        WHERE identity_scope_id = NEW.identity_scope_id AND application_key = NEW.application_key
          AND service_principal_id = NEW.service_principal_id
          AND client_registration_id = NEW.client_registration_id AND status = 2 FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Mandate requires an active client';
    END IF;

    PERFORM 1 FROM identity_access.tenants
        WHERE identity_scope_id = NEW.identity_scope_id AND tenant_id = NEW.tenant_id AND status = 1 FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Mandate requires an active tenant';
    END IF;

    PERFORM 1 FROM identity_access.application_security_model_registrations
        WHERE identity_scope_id = NEW.identity_scope_id AND application_key = NEW.application_key
          AND model_version = NEW.model_version AND manifest_sha256 = NEW.manifest_sha256 FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Mandate requires an exact registered manifest';
    END IF;

    PERFORM 1 FROM identity_access.resource_scopes
        WHERE identity_scope_id = NEW.identity_scope_id AND tenant_id = NEW.tenant_id
          AND application_key = NEW.application_key AND resource_scope_id = NEW.resource_scope_id
          AND scope_model_version = NEW.model_version AND scope_type_key = NEW.scope_type_key
          AND external_resource_id = NEW.external_resource_id AND status = 1 FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Mandate requires an exact active resource';
    END IF;

    RETURN NEW;
END
$$;

CREATE TRIGGER trg_service_mandate_event_guard
BEFORE INSERT OR UPDATE OR DELETE ON identity_access.service_operation_mandate_events
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_operation_mandate_event();

CREATE TRIGGER trg_service_mandate_event_no_truncate
BEFORE TRUNCATE ON identity_access.service_operation_mandate_events
FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_operation_mandate_event();

CREATE TRIGGER trg_security_mutation_service_mandate_events
AFTER INSERT ON identity_access.service_operation_mandate_events
FOR EACH ROW EXECUTE FUNCTION identity_access.capture_security_mutation(
    'identity_scope_id', 'application_key', 'mandate_id', 'revision', 'mandate_version',
    'event_kind', 'service_principal_id', 'client_registration_id', 'tenant_id', 'resource_scope_id');

-- Resolve the newest event FIRST. Never filter on active state or requested
-- version before resolving the head: that would resurrect a predecessor.
-- A head is metadata, not an admission. Consumers must still check the clock,
-- requested version, exact prepared operation, actor/route and current RBAC.
CREATE VIEW identity_access.service_operation_mandate_heads AS
SELECT DISTINCT ON (identity_scope_id, application_key, mandate_id) *
FROM identity_access.service_operation_mandate_events
ORDER BY identity_scope_id, application_key, mandate_id, revision DESC;

REVOKE ALL ON identity_access.service_operation_mandate_events FROM PUBLIC;
REVOKE ALL ON identity_access.service_operation_mandate_heads FROM PUBLIC;
