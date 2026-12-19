-- GI-03 qualification only. No privilege, runtime activation or V1 rewrite.
-- Each operation has one parent stream per placement and tenant.
-- Membership and service exclusion are shared across operations.
CREATE TABLE identity_access.service_governance_events (
    event_id uuid PRIMARY KEY CHECK (event_id <> '00000000-0000-0000-0000-000000000000'),
    identity_scope_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    service_principal_id uuid NOT NULL,
    client_registration_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    model_version integer NOT NULL CHECK (model_version > 0),
    manifest_sha256 char(64) NOT NULL CHECK (manifest_sha256 ~ '^[0-9a-f]{64}$'),
    stream_kind text NOT NULL,
    operation_key varchar(64) CHECK (operation_key ~ '^[a-z][a-z0-9-]{0,63}$'),
    resource_scope_id uuid,
    resource_version bigint CHECK (resource_version > 0),
    scope_type_key varchar(64),
    external_resource_id varchar(200),
    revision bigint NOT NULL CHECK (revision > 0),
    action text NOT NULL,
    mandate_id uuid CHECK (mandate_id <> '00000000-0000-0000-0000-000000000000'),
    mandate_version integer CHECK (mandate_version > 0),
    not_before timestamptz,
    expires_at timestamptz,
    recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    FOREIGN KEY (identity_scope_id, application_key, service_principal_id, client_registration_id)
        REFERENCES identity_access.service_client_registrations
        (identity_scope_id, application_key, service_principal_id, client_registration_id),
    FOREIGN KEY (identity_scope_id, tenant_id) REFERENCES identity_access.tenants,
    FOREIGN KEY (identity_scope_id, application_key, model_version)
        REFERENCES identity_access.application_security_model_registrations,
    FOREIGN KEY (identity_scope_id, tenant_id, application_key, resource_scope_id)
        REFERENCES identity_access.resource_scopes,
    CHECK ((stream_kind = 'parent' AND operation_key IS NOT NULL AND resource_scope_id IS NULL
            AND action IN ('issue','renew','revoke'))
        OR (stream_kind = 'membership' AND operation_key IS NULL AND resource_scope_id IS NOT NULL
            AND action IN ('enroll','remove'))
        OR (stream_kind = 'service' AND operation_key IS NULL AND resource_scope_id IS NOT NULL
            AND action IN ('exclude','clear'))
        OR (stream_kind = 'operation' AND operation_key IS NOT NULL AND resource_scope_id IS NOT NULL
            AND action IN ('direct','inherit','exclude'))),
    CHECK ((resource_scope_id IS NULL AND num_nonnulls(resource_version,scope_type_key,external_resource_id)=0)
        OR (resource_scope_id IS NOT NULL AND num_nonnulls(resource_version,scope_type_key,external_resource_id)=3)),
    CHECK ((stream_kind <> 'parent' AND num_nonnulls(mandate_id,mandate_version,not_before,expires_at)=0)
        OR (stream_kind = 'parent' AND mandate_id IS NOT NULL AND mandate_version IS NOT NULL
            AND not_before IS NOT NULL AND isfinite(not_before)
            AND (expires_at IS NULL OR (isfinite(expires_at) AND expires_at > not_before
                AND expires_at - not_before <= interval '24 hours'))))
);

-- Separate indexes also support servers predating UNIQUE NULLS NOT DISTINCT.
CREATE UNIQUE INDEX uq_governance_revision ON identity_access.service_governance_events
    (identity_scope_id,application_key,service_principal_id,client_registration_id,tenant_id,stream_kind,
     (coalesce(operation_key,'')),(coalesce(resource_scope_id::text,'')),revision DESC);
CREATE UNIQUE INDEX uq_governance_issued ON identity_access.service_governance_events
    (identity_scope_id,application_key,mandate_id) WHERE action='issue';

CREATE FUNCTION identity_access.guard_service_governance_event() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, identity_access AS $$
DECLARE
    prev identity_access.service_governance_events%ROWTYPE;
    at_time timestamptz := clock_timestamp();
BEGIN
    IF TG_OP <> 'INSERT' THEN
        RAISE EXCEPTION USING ERRCODE='55000', MESSAGE='Governance events are immutable';
    END IF;
    NEW.recorded_at := at_time;
    SELECT * INTO prev FROM identity_access.service_governance_events
      WHERE identity_scope_id=NEW.identity_scope_id AND application_key=NEW.application_key
        AND service_principal_id=NEW.service_principal_id AND client_registration_id=NEW.client_registration_id
        AND tenant_id=NEW.tenant_id AND stream_kind=NEW.stream_kind
        AND coalesce(operation_key,'')=coalesce(NEW.operation_key,'')
        AND coalesce(resource_scope_id::text,'')=coalesce(NEW.resource_scope_id::text,'')
      ORDER BY revision DESC LIMIT 1;
    IF NEW.revision <> coalesce(prev.revision,0)+1 THEN
        RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Expected the next governance revision';
    END IF;
    IF NEW.stream_kind='parent' THEN
        IF NEW.action='issue' THEN
            IF (prev.revision IS NOT NULL AND prev.action<>'revoke') OR NEW.mandate_version<>1 THEN
                RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Issue requires a new identity and no active predecessor';
            END IF;
        ELSE
            IF prev.revision IS NULL OR prev.action='revoke'
                OR (NEW.mandate_id,NEW.model_version,NEW.manifest_sha256) IS DISTINCT FROM
                   (prev.mandate_id,prev.model_version,prev.manifest_sha256) THEN
                RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Parent identity changed or revoked';
            END IF;
            IF NEW.action='revoke' AND (NEW.mandate_version,NEW.not_before,NEW.expires_at)
                IS DISTINCT FROM (prev.mandate_version,prev.not_before,prev.expires_at) THEN
                RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Revocation must preserve the head';
            END IF;
            IF NEW.action='renew' AND (prev.expires_at IS NULL OR NEW.expires_at IS NULL
                OR prev.expires_at>at_time OR NEW.not_before<prev.expires_at
                OR NEW.not_before<at_time-interval '60 seconds' OR NEW.not_before>at_time
                OR NEW.expires_at<=at_time OR NEW.mandate_version::bigint<>prev.mandate_version::bigint+1) THEN
                RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Invalid temporary successor';
            END IF;
        END IF;
    ELSIF (NEW.action='clear' AND prev.action IS DISTINCT FROM 'exclude')
       OR (NEW.action='remove' AND prev.action IS DISTINCT FROM 'enroll') THEN
        RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Missing predecessor';
    END IF;
    IF NEW.action='revoke' THEN RETURN NEW; END IF;
    PERFORM 1 FROM identity_access.application_security_model_registrations
      WHERE identity_scope_id=NEW.identity_scope_id AND application_key=NEW.application_key
        AND model_version=NEW.model_version AND manifest_sha256=NEW.manifest_sha256 FOR SHARE;
    IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Manifest mismatch'; END IF;
    IF NEW.resource_scope_id IS NOT NULL THEN
        PERFORM 1 FROM identity_access.resource_scopes
          WHERE identity_scope_id=NEW.identity_scope_id AND tenant_id=NEW.tenant_id
            AND application_key=NEW.application_key AND resource_scope_id=NEW.resource_scope_id
            AND scope_type_key=NEW.scope_type_key AND external_resource_id=NEW.external_resource_id
            AND scope_model_version=NEW.model_version AND row_version=NEW.resource_version
            AND (status=1 OR NEW.action IN ('remove','exclude')) FOR SHARE;
        IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Invalid resource pin'; END IF;
    END IF;
    IF NEW.action NOT IN ('remove','exclude') THEN
        PERFORM 1 FROM identity_access.service_client_registrations c
          JOIN identity_access.service_principals p USING(identity_scope_id,application_key,service_principal_id)
          JOIN identity_access.tenants t USING(identity_scope_id)
          WHERE c.identity_scope_id=NEW.identity_scope_id AND c.application_key=NEW.application_key
            AND c.service_principal_id=NEW.service_principal_id AND c.client_registration_id=NEW.client_registration_id
            AND t.tenant_id=NEW.tenant_id AND c.status=2 AND p.status=2 AND t.status=1 FOR SHARE;
        IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Inactive service or tenant'; END IF;
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER governance_append BEFORE INSERT OR UPDATE OR DELETE ON identity_access.service_governance_events
    FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_governance_event();
CREATE TRIGGER governance_no_truncate BEFORE TRUNCATE ON identity_access.service_governance_events
    FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_governance_event();
CREATE TRIGGER governance_audit AFTER INSERT ON identity_access.service_governance_events
    FOR EACH ROW EXECUTE FUNCTION identity_access.capture_security_mutation(
        'identity_scope_id','application_key','event_id','client_registration_id','tenant_id','stream_kind','revision','action');

CREATE VIEW identity_access.service_governance_heads AS
SELECT DISTINCT ON (identity_scope_id,application_key,service_principal_id,client_registration_id,
    tenant_id,stream_kind,coalesce(operation_key,''),coalesce(resource_scope_id::text,'')) *
FROM identity_access.service_governance_events
ORDER BY identity_scope_id,application_key,service_principal_id,client_registration_id,
    tenant_id,stream_kind,coalesce(operation_key,''),coalesce(resource_scope_id::text,''),revision DESC;
REVOKE ALL ON identity_access.service_governance_events, identity_access.service_governance_heads FROM PUBLIC;

-- Bound the reverse lookup of existing V1 identities to one placement and resource.
CREATE INDEX ix_governance_direct_lookup ON identity_access.service_operation_mandate_events
    (identity_scope_id,application_key,service_principal_id,client_registration_id,tenant_id,
     resource_scope_id,operation_key,mandate_id,revision DESC);
