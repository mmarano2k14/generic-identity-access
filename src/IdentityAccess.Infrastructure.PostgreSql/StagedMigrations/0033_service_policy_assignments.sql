-- SI-04b staged candidate. Explicit isolated qualification only.
-- Reuse existing published managed policy versions and registered application models.
CREATE TABLE identity_access.service_policy_assignments
(
    identity_scope_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    service_principal_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    assignment_id uuid NOT NULL,
    policy_id uuid NOT NULL,
    policy_version integer NOT NULL,
    model_version integer NOT NULL,
    resource_scope_id uuid NULL,
    target_key text GENERATED ALWAYS AS (COALESCE(resource_scope_id::text, 'tenant')) STORED,
    status smallint NOT NULL DEFAULT 1,
    row_version bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    CONSTRAINT pk_service_policy_assignments PRIMARY KEY (identity_scope_id, application_key, assignment_id),
    CONSTRAINT fk_service_assignment_principal FOREIGN KEY
        (identity_scope_id, application_key, service_principal_id)
        REFERENCES identity_access.service_principals (identity_scope_id, application_key, service_principal_id)
        ON DELETE RESTRICT,
    CONSTRAINT fk_service_assignment_tenant FOREIGN KEY (identity_scope_id, tenant_id)
        REFERENCES identity_access.tenants (identity_scope_id, tenant_id) ON DELETE RESTRICT,
    CONSTRAINT fk_service_assignment_policy_model FOREIGN KEY
        (identity_scope_id, application_key, policy_id, policy_version, model_version)
        REFERENCES identity_access.managed_policy_versions
        (identity_scope_id, application_key, policy_id, policy_version, model_version) ON DELETE RESTRICT,
    CONSTRAINT fk_service_assignment_registered_model FOREIGN KEY
        (identity_scope_id, application_key, model_version)
        REFERENCES identity_access.application_security_model_registrations
        (identity_scope_id, application_key, model_version) ON DELETE RESTRICT,
    CONSTRAINT fk_service_assignment_resource FOREIGN KEY
        (identity_scope_id, tenant_id, application_key, resource_scope_id)
        REFERENCES identity_access.resource_scopes
        (identity_scope_id, tenant_id, application_key, resource_scope_id) ON DELETE RESTRICT,
    CONSTRAINT ck_service_assignment_identifier CHECK
        (assignment_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT ck_service_assignment_status CHECK (status IN (1, 2, 3)),
    CONSTRAINT ck_service_assignment_version CHECK (row_version > 0)
);

-- A revoked assignment retains its history. A new explicit assignment must have a new ID.
CREATE UNIQUE INDEX uq_service_assignment_live_target
    ON identity_access.service_policy_assignments
       (identity_scope_id, application_key, service_principal_id, tenant_id,
        policy_id, policy_version, model_version, target_key)
    WHERE status IN (1, 2);

CREATE INDEX ix_service_assignment_active_projection
    ON identity_access.service_policy_assignments
       (identity_scope_id, application_key, service_principal_id, tenant_id, model_version, resource_scope_id)
    WHERE status = 2;

CREATE FUNCTION identity_access.guard_service_policy_assignment()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'DELETE' OR TG_OP = 'TRUNCATE' THEN
        RAISE EXCEPTION USING ERRCODE = '55000', MESSAGE = 'Service policy assignments must be retained';
    END IF;

    IF TG_OP = 'INSERT' THEN
        IF NEW.status <> 1 OR NEW.row_version <> 1 THEN
            RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'New service assignment must be pending at version one';
        END IF;
    ELSE
        -- Compare immutable coordinates explicitly, without reading a generated column.
        IF ROW(NEW.identity_scope_id, NEW.application_key, NEW.service_principal_id,
               NEW.tenant_id, NEW.assignment_id, NEW.policy_id, NEW.policy_version,
               NEW.model_version, NEW.resource_scope_id, NEW.created_at)
            IS DISTINCT FROM
           ROW(OLD.identity_scope_id, OLD.application_key, OLD.service_principal_id,
               OLD.tenant_id, OLD.assignment_id, OLD.policy_id, OLD.policy_version,
               OLD.model_version, OLD.resource_scope_id, OLD.created_at)
           OR NEW.row_version <> OLD.row_version + 1
           OR NOT ((OLD.status = 1 AND NEW.status IN (2, 3))
                   OR (OLD.status = 2 AND NEW.status = 3)) THEN
            RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Invalid service assignment lifecycle transition';
        END IF;

        -- Revocation remains available even if an authority parent is no longer active.
        IF NEW.status = 3 THEN
            RETURN NEW;
        END IF;
    END IF;

    -- Creation and activation both require exact eligible parent rows.
    -- Shared locks serialize against changes in their current lifecycle state.
    PERFORM 1 FROM identity_access.service_principals
      WHERE identity_scope_id = NEW.identity_scope_id AND application_key = NEW.application_key
        AND service_principal_id = NEW.service_principal_id AND status = 2 FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Service assignment requires an active principal';
    END IF;

    PERFORM 1 FROM identity_access.tenants
      WHERE identity_scope_id = NEW.identity_scope_id AND tenant_id = NEW.tenant_id
        AND status = 1 FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Service assignment requires an active tenant';
    END IF;

    PERFORM 1 FROM identity_access.managed_policies
      WHERE identity_scope_id = NEW.identity_scope_id AND application_key = NEW.application_key
        AND policy_id = NEW.policy_id AND status = 1 FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Service assignment requires an active managed policy';
    END IF;

    PERFORM 1 FROM identity_access.managed_policy_versions
      WHERE identity_scope_id = NEW.identity_scope_id AND application_key = NEW.application_key
        AND policy_id = NEW.policy_id AND policy_version = NEW.policy_version
        AND model_version = NEW.model_version AND published_at IS NOT NULL FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Service assignment requires an exact published policy version';
    END IF;

    PERFORM 1 FROM identity_access.application_security_model_registrations
      WHERE identity_scope_id = NEW.identity_scope_id AND application_key = NEW.application_key
        AND model_version = NEW.model_version FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Service assignment requires a registered model';
    END IF;

    IF NEW.resource_scope_id IS NOT NULL THEN
        PERFORM 1 FROM identity_access.resource_scopes
          WHERE identity_scope_id = NEW.identity_scope_id AND tenant_id = NEW.tenant_id
            AND application_key = NEW.application_key AND resource_scope_id = NEW.resource_scope_id
            AND scope_model_version = NEW.model_version AND status = 1 FOR SHARE;
        IF NOT FOUND THEN
            RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Service assignment requires an exact active resource and model';
        END IF;
    END IF;

    RETURN NEW;
END
$$;

CREATE TRIGGER trg_service_policy_assignment_lifecycle
BEFORE INSERT OR UPDATE OR DELETE ON identity_access.service_policy_assignments
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_policy_assignment();

CREATE TRIGGER trg_service_policy_assignment_no_truncate
BEFORE TRUNCATE ON identity_access.service_policy_assignments
FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_policy_assignment();

CREATE TRIGGER trg_security_mutation_service_policy_assignments
AFTER INSERT OR UPDATE ON identity_access.service_policy_assignments
FOR EACH ROW EXECUTE FUNCTION identity_access.capture_security_mutation(
    'identity_scope_id', 'application_key', 'service_principal_id', 'tenant_id',
    'assignment_id', 'policy_id', 'policy_version', 'model_version', 'resource_scope_id');
