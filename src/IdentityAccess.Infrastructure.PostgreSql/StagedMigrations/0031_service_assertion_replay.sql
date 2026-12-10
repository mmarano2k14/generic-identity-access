-- Staged SI-03c2 candidate. Apply only through the explicit scratch qualification path.
-- One permanent consumption identity per registered client, independent of key rotation.
CREATE TABLE identity_access.service_assertion_replay_receipts
(
    client_registration_id uuid NOT NULL,
    assertion_id uuid NOT NULL,
    identity_scope_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    service_principal_id uuid NOT NULL,
    key_id uuid NOT NULL,
    principal_version bigint NOT NULL,
    client_version bigint NOT NULL,
    key_version bigint NOT NULL,
    issued_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    consumed_at timestamptz NOT NULL,
    CONSTRAINT pk_service_assertion_replay PRIMARY KEY (client_registration_id, assertion_id),
    CONSTRAINT fk_service_assertion_client FOREIGN KEY
        (identity_scope_id, application_key, service_principal_id, client_registration_id)
        REFERENCES identity_access.service_client_registrations
            (identity_scope_id, application_key, service_principal_id, client_registration_id)
        ON DELETE RESTRICT,
    CONSTRAINT fk_service_assertion_key FOREIGN KEY (client_registration_id, key_id)
        REFERENCES identity_access.service_client_keys (client_registration_id, key_id)
        ON DELETE RESTRICT,
    CONSTRAINT ck_service_assertion_identifier CHECK
        (assertion_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT ck_service_assertion_versions CHECK
        (principal_version > 0 AND client_version > 0 AND key_version > 0),
    CONSTRAINT ck_service_assertion_times CHECK
        (isfinite(issued_at) AND isfinite(expires_at) AND isfinite(consumed_at)
         AND issued_at <= consumed_at AND consumed_at < expires_at
         AND expires_at > issued_at AND expires_at - issued_at <= interval '120 seconds')
);

-- No cleanup until a bounded retention and recovery policy has been qualified.
CREATE FUNCTION identity_access.guard_service_assertion_replay_receipt()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION USING ERRCODE = '55000',
        MESSAGE = 'Service assertion consumption receipts must be retained';
END
$$;

CREATE TRIGGER trg_service_assertion_receipt_immutable
BEFORE UPDATE OR DELETE ON identity_access.service_assertion_replay_receipts
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_assertion_replay_receipt();

CREATE TRIGGER trg_service_assertion_receipt_no_truncate
BEFORE TRUNCATE ON identity_access.service_assertion_replay_receipts
FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_assertion_replay_receipt();
