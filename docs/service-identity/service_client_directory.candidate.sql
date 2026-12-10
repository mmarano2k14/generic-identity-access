-- SI-03b2a review candidate for future migration 0030.
-- Requires staged service principal migration 0029.
-- Not embedded or discovered by any migrator. Do not apply to an operational database.

ALTER TABLE identity_access.service_principals
    ADD CONSTRAINT uq_service_principals_exact_application
    UNIQUE (identity_scope_id, application_key, service_principal_id);

CREATE TABLE identity_access.service_client_registrations
(
    client_registration_id uuid NOT NULL,
    identity_scope_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    service_principal_id uuid NOT NULL,
    status smallint NOT NULL DEFAULT 1,
    row_version bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    CONSTRAINT pk_service_client_registrations PRIMARY KEY (client_registration_id),
    CONSTRAINT uq_service_client_exact_parent
        UNIQUE (identity_scope_id, application_key, service_principal_id, client_registration_id),
    CONSTRAINT fk_service_client_principal
        FOREIGN KEY (identity_scope_id, application_key, service_principal_id)
        REFERENCES identity_access.service_principals (identity_scope_id, application_key, service_principal_id)
        ON DELETE RESTRICT,
    CONSTRAINT ck_service_client_id CHECK (client_registration_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT ck_service_client_status CHECK (status IN (1, 2, 3, 4)),
    CONSTRAINT ck_service_client_version CHECK (row_version > 0)
);

CREATE TABLE identity_access.service_client_keys
(
    client_registration_id uuid NOT NULL,
    key_id uuid NOT NULL,
    identity_scope_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    service_principal_id uuid NOT NULL,
    public_key_der bytea NOT NULL,
    public_key_sha256 varchar(64) NOT NULL,
    not_before timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    status smallint NOT NULL DEFAULT 1,
    row_version bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    CONSTRAINT pk_service_client_keys PRIMARY KEY (client_registration_id, key_id),
    CONSTRAINT fk_service_client_keys_client
        FOREIGN KEY (identity_scope_id, application_key, service_principal_id, client_registration_id)
        REFERENCES identity_access.service_client_registrations
            (identity_scope_id, application_key, service_principal_id, client_registration_id)
        ON DELETE RESTRICT,
    CONSTRAINT uq_service_client_public_key_sha256 UNIQUE (public_key_sha256),
    CONSTRAINT ck_service_client_key_id CHECK (key_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT ck_service_client_key_length CHECK (octet_length(public_key_der) BETWEEN 1 AND 1024),
    CONSTRAINT ck_service_client_key_fingerprint CHECK
        (public_key_sha256 ~ '^[0-9a-f]{64}$'
         AND encode(sha256(public_key_der), 'hex') = public_key_sha256),
    CONSTRAINT ck_service_client_key_interval CHECK
        (isfinite(not_before) AND isfinite(expires_at) AND expires_at > not_before),
    CONSTRAINT ck_service_client_key_status CHECK (status IN (1, 2, 3)),
    CONSTRAINT ck_service_client_key_version CHECK (row_version > 0)
);

CREATE FUNCTION identity_access.guard_service_client_directory_lifecycle()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'DELETE' OR TG_OP = 'TRUNCATE' THEN
        RAISE EXCEPTION USING ERRCODE = '55000',
            MESSAGE = 'Service client registrations and keys must be retained';
    END IF;

    IF TG_OP = 'INSERT' THEN
        IF NEW.status <> 1 OR NEW.row_version <> 1 THEN
            RAISE EXCEPTION USING ERRCODE = '23514',
                MESSAGE = 'New service client or key must be pending at version one';
        END IF;
        RETURN NEW;
    END IF;

    IF (to_jsonb(NEW) - ARRAY['status', 'row_version', 'updated_at'])
        IS DISTINCT FROM
       (to_jsonb(OLD) - ARRAY['status', 'row_version', 'updated_at']) THEN
        RAISE EXCEPTION USING ERRCODE = '23514',
            MESSAGE = 'Service client and key registration metadata are immutable';
    END IF;

    IF NEW.row_version <> OLD.row_version + 1 THEN
        RAISE EXCEPTION USING ERRCODE = '23514',
            MESSAGE = 'Service client directory version must advance by one';
    END IF;

    IF TG_TABLE_NAME = 'service_client_registrations' THEN
        IF NOT ((OLD.status = 1 AND NEW.status IN (2, 4))
                OR (OLD.status = 2 AND NEW.status IN (3, 4))
                OR (OLD.status = 3 AND NEW.status IN (2, 4))) THEN
            RAISE EXCEPTION USING ERRCODE = '23514',
                MESSAGE = 'Invalid service client lifecycle transition';
        END IF;
    ELSIF TG_TABLE_NAME = 'service_client_keys' THEN
        IF NOT ((OLD.status = 1 AND NEW.status IN (2, 3))
                OR (OLD.status = 2 AND NEW.status = 3)) THEN
            RAISE EXCEPTION USING ERRCODE = '23514',
                MESSAGE = 'Invalid service client key lifecycle transition';
        END IF;
    ELSE
        RAISE EXCEPTION USING ERRCODE = '55000',
            MESSAGE = 'Unexpected service client directory table';
    END IF;

    RETURN NEW;
END
$$;

CREATE TRIGGER trg_service_client_registrations_lifecycle
BEFORE INSERT OR UPDATE OR DELETE ON identity_access.service_client_registrations
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_client_directory_lifecycle();

CREATE TRIGGER trg_service_client_registrations_no_truncate
BEFORE TRUNCATE ON identity_access.service_client_registrations
FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_client_directory_lifecycle();

CREATE TRIGGER trg_service_client_keys_lifecycle
BEFORE INSERT OR UPDATE OR DELETE ON identity_access.service_client_keys
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_client_directory_lifecycle();

CREATE TRIGGER trg_service_client_keys_no_truncate
BEFORE TRUNCATE ON identity_access.service_client_keys
FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_client_directory_lifecycle();

CREATE TRIGGER trg_security_mutation_service_client_registrations
AFTER INSERT OR UPDATE ON identity_access.service_client_registrations
FOR EACH ROW EXECUTE FUNCTION identity_access.capture_security_mutation(
    'identity_scope_id', 'application_key', 'service_principal_id', 'client_registration_id');

CREATE TRIGGER trg_security_mutation_service_client_keys
AFTER INSERT OR UPDATE ON identity_access.service_client_keys
FOR EACH ROW EXECUTE FUNCTION identity_access.capture_security_mutation(
    'identity_scope_id', 'application_key', 'service_principal_id', 'client_registration_id', 'key_id');
