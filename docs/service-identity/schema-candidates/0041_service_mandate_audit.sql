-- Explicit disposable installation after 0040. No grants or changes to existing evaluations.
CREATE TABLE identity_access.service_mandate_audit_details (
    event_id uuid PRIMARY KEY REFERENCES identity_access.service_authorization_events(event_id),
    reason text NOT NULL CHECK (reason IN ('InvalidSnapshot','TargetMismatch','Excluded','ConflictingSelection',
        'MembershipRequired','DirectHistoryRequiresReview','ExactRequired','ParentRequired','ExactSelected','ParentSelected')),
    source text NOT NULL CHECK (source IN ('None','Exact','Tenant')),
    mandate_id uuid CHECK (mandate_id <> '00000000-0000-0000-0000-000000000000'),
    mandate_version integer CHECK (mandate_version > 0),
    resource_version bigint CHECK (resource_version > 0),
    parent_revision bigint CHECK (parent_revision > 0),
    membership_revision bigint CHECK (membership_revision > 0),
    service_revision bigint CHECK (service_revision > 0),
    operation_revision bigint CHECK (operation_revision > 0),
    direct_revision bigint CHECK (direct_revision > 0),
    CHECK ((source='None' AND num_nonnulls(mandate_id,mandate_version,resource_version,parent_revision,
        membership_revision,service_revision,operation_revision,direct_revision)=0)
        OR (mandate_id IS NOT NULL AND mandate_version IS NOT NULL AND resource_version IS NOT NULL
            AND ((source='Exact' AND direct_revision IS NOT NULL) OR
                 (source='Tenant' AND parent_revision IS NOT NULL AND membership_revision IS NOT NULL AND direct_revision IS NULL))))
);

CREATE FUNCTION identity_access.validate_mandate_audit_detail() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    e identity_access.service_authorization_events%ROWTYPE;
    item record;
    g identity_access.service_governance_events%ROWTYPE;
BEGIN
    SELECT * INTO e FROM identity_access.service_authorization_events WHERE event_id=NEW.event_id;
    IF NOT FOUND THEN RAISE EXCEPTION USING ERRCODE='23503', MESSAGE='Missing service evaluation'; END IF;
    IF e.decision=4 AND NOT ((NEW.source='Exact' AND NEW.reason='ExactSelected')
        OR (NEW.source='Tenant' AND NEW.reason='ParentSelected')) THEN
        RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Missing selected mandate';
    END IF;
    IF NEW.source='None' THEN RETURN NEW; END IF;
    IF e.resource_scope_id IS NULL OR e.operation_key IS NULL THEN
        RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Missing concrete operation target';
    END IF;
    IF NEW.source='Exact' AND NOT EXISTS (
        SELECT FROM identity_access.service_operation_mandate_events d
        WHERE d.identity_scope_id=e.identity_scope_id AND d.application_key=e.application_key
          AND d.service_principal_id=e.service_principal_id AND d.client_registration_id=e.client_registration_id
          AND d.operation_key=e.operation_key AND d.model_version=e.model_version AND d.tenant_id=e.tenant_id
          AND d.resource_scope_id=e.resource_scope_id AND d.mandate_id=NEW.mandate_id
          AND d.mandate_version=NEW.mandate_version AND d.revision=NEW.direct_revision
          AND d.event_kind IN ('imported','activated')) THEN
        RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Direct evidence mismatch';
    END IF;
    -- Resolve historical references, never reinterpret a later head as the evaluated version.
    FOR item IN SELECT * FROM (VALUES ('parent',NEW.parent_revision),('membership',NEW.membership_revision),
        ('operation',NEW.operation_revision),('service',NEW.service_revision)) v(kind,rev) WHERE rev IS NOT NULL LOOP
        SELECT * INTO g FROM identity_access.service_governance_events h
        WHERE h.identity_scope_id=e.identity_scope_id AND h.application_key=e.application_key
          AND h.service_principal_id=e.service_principal_id AND h.client_registration_id=e.client_registration_id
          AND h.tenant_id=e.tenant_id AND h.stream_kind=item.kind AND h.revision=item.rev
          AND coalesce(h.operation_key,'')=CASE WHEN item.kind IN ('operation','parent') THEN e.operation_key ELSE '' END
          AND coalesce(h.resource_scope_id::text,'')=CASE WHEN item.kind='parent' THEN '' ELSE e.resource_scope_id::text END;
        IF NOT FOUND OR (item.kind<>'parent' AND (g.resource_version<>NEW.resource_version OR g.model_version<>e.model_version))
           OR (item.kind='parent' AND NEW.source='Tenant' AND (g.mandate_id<>NEW.mandate_id
               OR g.mandate_version<>NEW.mandate_version OR g.model_version<>e.model_version OR g.action='revoke'))
           OR (item.kind='membership' AND NEW.source='Tenant' AND g.action<>'enroll')
           OR (item.kind='service' AND g.action<>'clear')
           OR (item.kind='operation' AND g.action<>CASE WHEN NEW.source='Tenant' THEN 'inherit' ELSE 'direct' END) THEN
            RAISE EXCEPTION USING ERRCODE='23514', MESSAGE='Governance evidence mismatch';
        END IF;
    END LOOP;
    RETURN NEW;
END $$;
CREATE TRIGGER validate_detail BEFORE INSERT ON identity_access.service_mandate_audit_details
    FOR EACH ROW EXECUTE FUNCTION identity_access.validate_mandate_audit_detail();
CREATE TRIGGER retain_detail BEFORE UPDATE OR DELETE ON identity_access.service_mandate_audit_details
    FOR EACH ROW EXECUTE FUNCTION identity_access.guard_service_authorization_event();
CREATE TRIGGER retain_detail_table BEFORE TRUNCATE ON identity_access.service_mandate_audit_details
    FOR EACH STATEMENT EXECUTE FUNCTION identity_access.guard_service_authorization_event();
