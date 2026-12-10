-- SI-02a review candidate only. Deliberately outside the embedded Migrations directory.
-- Do not apply to a running shared database. Promote only after isolated native qualification.

CREATE TABLE identity_access.service_principals
(
    identity_scope_id uuid NOT NULL,
    service_principal_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    display_name varchar(200) NOT NULL,
    status smallint NOT NULL DEFAULT 1,
    row_version bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    CONSTRAINT pk_service_principals PRIMARY KEY (identity_scope_id, service_principal_id),
    CONSTRAINT ck_service_principals_scope CHECK (identity_scope_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT ck_service_principals_id CHECK (service_principal_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT ck_service_principals_application CHECK (application_key ~ '^[a-z][a-z0-9-]{0,63}$'),
    CONSTRAINT ck_service_principals_name CHECK (length(display_name) > 0 AND btrim(display_name) = display_name AND display_name !~ '[[:cntrl:]]'),
    CONSTRAINT ck_service_principals_status CHECK (status IN (1, 2, 3, 4)),
    CONSTRAINT ck_service_principals_version CHECK (row_version > 0)
);

CREATE INDEX ix_service_principals_application
    ON identity_access.service_principals (identity_scope_id, application_key, service_principal_id);

CREATE FUNCTION identity_access.guard_service_principal_lifecycle()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.status <> 1 OR NEW.row_version <> 1 THEN
            RAISE EXCEPTION USING ERRCODE = '23514',
                MESSAGE = 'New service registration must be pending at version one';
        END IF;
        RETURN NEW;
    END IF;

    IF TG_OP = 'DELETE' OR TG_OP = 'TRUNCATE' THEN
        RAISE EXCEPTION USING ERRCODE = '55000',
            MESSAGE = 'Service registrations must be retained; retire instead';
    END IF;

    IF NEW.identity_scope_id IS DISTINCT FROM OLD.identity_scope_id
       OR NEW.service_principal_id IS DISTINCT FROM OLD.service_principal_id
       OR NEW.application_key IS DISTINCT FROM OLD.application_key
       OR NEW.display_name IS DISTINCT FROM OLD.display_name
       OR NEW.created_at IS DISTINCT FROM OLD.created_at THEN
        RAISE EXCEPTION USING ERRCODE = '23514',
            MESSAGE = 'Service registration coordinates and metadata are immutable';
    END IF;

    IF NEW.row_version <> OLD.row_version + 1
       OR NOT ((OLD.status = 1 AND NEW.status IN (2, 4))
            OR (OLD.status = 2 AND NEW.status IN (3, 4))
            OR (OLD.status = 3 AND NEW.status IN (2, 4))) THEN
        RAISE EXCEPTION USING ERRCODE = '23514',
            MESSAGE = 'Invalid service registration lifecycle transition';
    END IF;

    RETURN NEW;
END
$$;

CREATE TRIGGER trg_service_principals_lifecycle
BEFORE INSERT OR UPDATE OR DELETE ON identity_access.service_principals
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_principal_lifecycle();

CREATE TRIGGER trg_service_principals_no_truncate
BEFORE TRUNCATE ON identity_access.service_principals
FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_principal_lifecycle();

CREATE TRIGGER trg_security_mutation_service_principals
AFTER INSERT OR UPDATE ON identity_access.service_principals
FOR EACH ROW EXECUTE FUNCTION identity_access.capture_security_mutation(
    'identity_scope_id',
    'application_key',
    'service_principal_id');
