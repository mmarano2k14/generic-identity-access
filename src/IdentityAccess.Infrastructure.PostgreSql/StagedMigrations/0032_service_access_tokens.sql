-- Staged SI-03d2a candidate, for explicit isolated qualification only.
-- Enforce one retained token registration per consumed assertion.
ALTER TABLE identity_access.service_assertion_replay_receipts
    ADD CONSTRAINT uq_service_assertion_exact_receipt
    UNIQUE (client_registration_id, assertion_id, identity_scope_id, application_key,
            service_principal_id, key_id, principal_version, client_version, key_version);

CREATE TABLE identity_access.service_access_tokens
(
    token_id uuid PRIMARY KEY,
    token_sha256 varchar(64) NOT NULL UNIQUE,
    issuer varchar(2048) NOT NULL,
    audience varchar(64) NOT NULL,
    client_registration_id uuid NOT NULL,
    assertion_id uuid NOT NULL,
    identity_scope_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    service_principal_id uuid NOT NULL,
    key_id uuid NOT NULL,
    public_key_sha256 varchar(64) NOT NULL,
    inventory_revision bigint NOT NULL,
    inventory_sha256 varchar(64) NOT NULL,
    principal_version bigint NOT NULL,
    client_version bigint NOT NULL,
    key_version bigint NOT NULL,
    issued_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    registered_at timestamptz NOT NULL,
    revoked_at timestamptz NULL,
    CONSTRAINT uq_service_token_assertion UNIQUE (client_registration_id, assertion_id),
    CONSTRAINT fk_service_token_exact_receipt FOREIGN KEY
        (client_registration_id, assertion_id, identity_scope_id, application_key,
         service_principal_id, key_id, principal_version, client_version, key_version)
        REFERENCES identity_access.service_assertion_replay_receipts
        (client_registration_id, assertion_id, identity_scope_id, application_key,
         service_principal_id, key_id, principal_version, client_version, key_version)
        ON DELETE RESTRICT,
    CONSTRAINT ck_service_token_identifier CHECK
        (token_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT ck_service_token_digests CHECK
        (token_sha256 ~ '^[0-9a-f]{64}$' AND public_key_sha256 ~ '^[0-9a-f]{64}$'
         AND inventory_sha256 ~ '^[0-9a-f]{64}$'),
    CONSTRAINT ck_service_token_profile CHECK
        (length(issuer) > 0 AND audience ~ '^[a-z][a-z0-9-]{0,63}$'
         AND inventory_revision > 0),
    CONSTRAINT ck_service_token_times CHECK
        (isfinite(issued_at) AND isfinite(expires_at) AND isfinite(registered_at)
         AND issued_at <= registered_at AND registered_at < expires_at
         AND expires_at > issued_at AND expires_at - issued_at <= interval '300 seconds'
         AND (revoked_at IS NULL OR (isfinite(revoked_at) AND revoked_at >= registered_at)))
);

-- Token-specific revocation is terminal. Retain issuance evidence until a safe
-- retention and recovery policy has been qualified.
CREATE FUNCTION identity_access.guard_service_access_token()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.revoked_at IS NOT NULL THEN
            RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'New service token must not be revoked';
        END IF;
        RETURN NEW;
    END IF;
    IF TG_OP = 'UPDATE' THEN
        IF OLD.revoked_at IS NULL AND NEW.revoked_at IS NOT NULL
           AND (to_jsonb(OLD) - 'revoked_at') = (to_jsonb(NEW) - 'revoked_at') THEN
            RETURN NEW;
        END IF;
    END IF;
    RAISE EXCEPTION USING ERRCODE = '55000', MESSAGE = 'Service token registration must be retained';
END
$$;

CREATE TRIGGER trg_service_access_token_immutable
BEFORE INSERT OR UPDATE OR DELETE ON identity_access.service_access_tokens
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_access_token();

CREATE TRIGGER trg_service_access_token_no_truncate
BEFORE TRUNCATE ON identity_access.service_access_tokens
FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_access_token();
