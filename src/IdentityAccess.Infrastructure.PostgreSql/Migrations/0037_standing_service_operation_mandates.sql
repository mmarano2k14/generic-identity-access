-- Standing service operation mandates: explicit null expiration, registry only.
-- Preserve all 0036 rows, existing view, indexes, triggers and audit coordinates.
-- A standing identity is imported once, then can only be terminally revoked.
-- Temporary identities cannot transition to standing by a successor.
ALTER TABLE identity_access.service_operation_mandate_events
    DROP CONSTRAINT ck_service_mandate_interval,
    ALTER COLUMN expires_at DROP NOT NULL,
    ADD CONSTRAINT ck_service_mandate_interval CHECK
        (isfinite(not_before) AND
            ((expires_at IS NULL AND event_kind IN ('imported','revoked')
              AND revision = CASE WHEN event_kind = 'imported' THEN 1 ELSE 2 END)
             OR (expires_at IS NOT NULL AND isfinite(expires_at)
                 AND expires_at > not_before AND expires_at - not_before <= interval '24 hours')));

CREATE OR REPLACE FUNCTION identity_access.guard_service_operation_mandate_event()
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
               OR NEW.not_before <> previous.not_before OR NEW.expires_at IS DISTINCT FROM previous.expires_at THEN
                RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Revocation must preserve the exact current version';
            END IF;
            -- Revocation remains available when an authority parent is disabled.
            RETURN NEW;
        END IF;

        IF NEW.event_kind <> 'activated'
           OR previous.expires_at IS NULL OR NEW.expires_at IS NULL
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

