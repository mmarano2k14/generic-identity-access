-- Staged SI-04c2a. Identifier-only decision evidence, separate from human audit.
ALTER TABLE identity_access.service_access_tokens ADD CONSTRAINT uq_service_token_audit_actor
    UNIQUE (token_id, identity_scope_id, application_key, service_principal_id, client_registration_id);

CREATE TABLE identity_access.service_authorization_events
(
    event_id uuid PRIMARY KEY,
    occurred_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    token_id uuid NOT NULL,
    identity_scope_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    service_principal_id uuid NOT NULL,
    client_registration_id uuid NOT NULL,
    operation_key varchar(64) NULL,
    model_version integer NULL,
    capability_resource varchar(64) NULL,
    capability_feature varchar(64) NULL,
    capability_action varchar(64) NULL,
    tenant_id uuid NULL,
    resource_scope_id uuid NULL,
    decision smallint NOT NULL,
    failure smallint NULL,
    CONSTRAINT fk_service_authorization_event_actor FOREIGN KEY
        (token_id, identity_scope_id, application_key, service_principal_id, client_registration_id)
        REFERENCES identity_access.service_access_tokens
        (token_id, identity_scope_id, application_key, service_principal_id, client_registration_id)
        ON DELETE RESTRICT,
    CONSTRAINT ck_service_authorization_event_id CHECK
        (event_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT ck_service_authorization_event_time CHECK (isfinite(occurred_at)),
    CONSTRAINT ck_service_authorization_event_decision CHECK
        (decision IN (1, 2, 3, 4) AND
         ((decision = 3 AND failure IS NOT NULL AND failure IN (1, 2))
          OR (decision <> 3 AND failure IS NULL))),
    CONSTRAINT ck_service_authorization_event_operation CHECK
        ((operation_key IS NULL AND model_version IS NULL AND capability_resource IS NULL
          AND capability_feature IS NULL AND capability_action IS NULL)
         OR (operation_key IS NOT NULL AND operation_key ~ '^[a-z][a-z0-9-]{0,63}$'
          AND model_version IS NOT NULL AND model_version > 0
          AND capability_resource IS NOT NULL AND capability_resource ~ '^[a-z][a-z0-9-]{0,63}$'
          AND capability_feature IS NOT NULL AND capability_feature ~ '^[a-z][a-z0-9-]{0,63}$'
          AND capability_action IS NOT NULL AND capability_action ~ '^[a-z][a-z0-9-]{0,63}$')),
    CONSTRAINT ck_service_authorization_event_target CHECK
        ((tenant_id IS NULL OR tenant_id <> '00000000-0000-0000-0000-000000000000'::uuid)
         AND (resource_scope_id IS NULL OR
             (tenant_id IS NOT NULL AND resource_scope_id <> '00000000-0000-0000-0000-000000000000'::uuid))
         AND (decision <> 4 OR (operation_key IS NOT NULL AND tenant_id IS NOT NULL)))
);

CREATE INDEX ix_service_authorization_events_actor_time
    ON identity_access.service_authorization_events
       (identity_scope_id, application_key, service_principal_id, occurred_at DESC, event_id);

CREATE FUNCTION identity_access.guard_service_authorization_event()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION USING ERRCODE = '55000', MESSAGE = 'Service authorization evidence must be retained';
END
$$;

CREATE TRIGGER trg_service_authorization_event_immutable
BEFORE UPDATE OR DELETE ON identity_access.service_authorization_events
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_authorization_event();

CREATE TRIGGER trg_service_authorization_event_no_truncate
BEFORE TRUNCATE ON identity_access.service_authorization_events
FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_authorization_event();
