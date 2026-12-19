-- Shared native groups with explicitly resource-scoped user assignments.
-- Existing group memberships retain their original tenant-level semantics.
ALTER TABLE identity_access.user_groups
    ADD COLUMN membership_scope_mode smallint NOT NULL DEFAULT 1,
    ADD CONSTRAINT ck_user_groups_membership_scope_mode
        CHECK (membership_scope_mode IN (1, 2)),
    ADD CONSTRAINT ck_user_groups_scoped_not_template
        CHECK (membership_scope_mode = 1 OR is_template = FALSE),
    ADD CONSTRAINT uq_user_groups_membership_scope_mode
        UNIQUE (identity_scope_id, tenant_id, application_key, group_id, membership_scope_mode);

-- A legacy edge can only refer to a legacy group. This FK also fences a
-- competing activation of scoped mode, even under snapshot isolation.
ALTER TABLE identity_access.group_memberships
    ADD COLUMN membership_scope_mode smallint NOT NULL DEFAULT 1,
    ADD CONSTRAINT ck_group_memberships_legacy_mode CHECK (membership_scope_mode = 1),
    ADD CONSTRAINT fk_group_memberships_legacy_mode FOREIGN KEY
        (identity_scope_id, tenant_id, application_key, group_id, membership_scope_mode)
        REFERENCES identity_access.user_groups
        (identity_scope_id, tenant_id, application_key, group_id, membership_scope_mode)
        ON UPDATE RESTRICT ON DELETE RESTRICT;

CREATE TABLE identity_access.scoped_group_memberships
(
    identity_scope_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    application_key varchar(64) NOT NULL,
    group_id uuid NOT NULL,
    tenant_membership_id uuid NOT NULL,
    resource_scope_id uuid NOT NULL,
    scope_model_version integer NOT NULL,
    membership_scope_mode smallint NOT NULL DEFAULT 2,
    created_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    CONSTRAINT pk_scoped_group_memberships PRIMARY KEY
        (identity_scope_id, tenant_id, application_key, group_id, tenant_membership_id, resource_scope_id),
    CONSTRAINT ck_scoped_group_memberships_mode CHECK (membership_scope_mode = 2),
    CONSTRAINT ck_scoped_group_memberships_model CHECK (scope_model_version > 0),
    CONSTRAINT fk_scoped_group_memberships_group FOREIGN KEY
        (identity_scope_id, tenant_id, application_key, group_id, membership_scope_mode)
        REFERENCES identity_access.user_groups
        (identity_scope_id, tenant_id, application_key, group_id, membership_scope_mode)
        ON UPDATE RESTRICT ON DELETE RESTRICT,
    CONSTRAINT fk_scoped_group_memberships_member FOREIGN KEY
        (identity_scope_id, tenant_id, tenant_membership_id)
        REFERENCES identity_access.tenant_memberships
        (identity_scope_id, tenant_id, membership_id) ON DELETE RESTRICT,
    CONSTRAINT fk_scoped_group_memberships_scope FOREIGN KEY
        (identity_scope_id, tenant_id, application_key, resource_scope_id)
        REFERENCES identity_access.resource_scopes
        (identity_scope_id, tenant_id, application_key, resource_scope_id) ON DELETE RESTRICT,
    CONSTRAINT fk_scoped_group_memberships_model FOREIGN KEY
        (identity_scope_id, application_key, scope_model_version)
        REFERENCES identity_access.application_security_models
        (identity_scope_id, application_key, model_version) ON DELETE RESTRICT
);

CREATE INDEX ix_scoped_group_memberships_subject
    ON identity_access.scoped_group_memberships
       (identity_scope_id, tenant_id, application_key, tenant_membership_id, resource_scope_id);
CREATE INDEX ix_scoped_group_memberships_resource
    ON identity_access.scoped_group_memberships
       (identity_scope_id, tenant_id, application_key, resource_scope_id, group_id);

CREATE FUNCTION identity_access.guard_group_membership_scope_mode()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.membership_scope_mode = 2 AND NEW.membership_scope_mode <> 2 THEN
        RAISE EXCEPTION USING ERRCODE = '23514',
            MESSAGE = 'A resource-scoped group cannot return to legacy membership mode.';
    END IF;
    IF OLD.membership_scope_mode <> NEW.membership_scope_mode AND
        (NEW.row_version <> OLD.row_version + 1 OR NEW.status <> 1 OR NEW.is_template) THEN
        RAISE EXCEPTION USING ERRCODE = '23514',
            MESSAGE = 'Group membership scope activation requires an active non-template group and the next version.';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_guard_group_membership_scope_mode
BEFORE UPDATE OF membership_scope_mode ON identity_access.user_groups
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_group_membership_scope_mode();

-- A model upgrade does not silently move an old assignment to the new model.
-- The insert pins the current model; authorization checks it again on each read.
CREATE FUNCTION identity_access.guard_scoped_group_membership()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'UPDATE' THEN
        RAISE EXCEPTION USING ERRCODE = '23514',
            MESSAGE = 'Scoped group membership coordinates are immutable. Remove and review a new assignment.';
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM identity_access.user_groups g
        JOIN identity_access.tenants t ON (t.identity_scope_id,t.tenant_id)=(g.identity_scope_id,g.tenant_id)
        JOIN identity_access.tenant_memberships tm ON (tm.identity_scope_id,tm.tenant_id)=(g.identity_scope_id,g.tenant_id)
        JOIN identity_access.users u ON (u.identity_scope_id,u.user_id)=(tm.identity_scope_id,tm.user_id)
        JOIN identity_access.resource_scopes rs ON
            (rs.identity_scope_id,rs.tenant_id,rs.application_key)=(g.identity_scope_id,g.tenant_id,g.application_key)
        WHERE (g.identity_scope_id,g.tenant_id,g.application_key,g.group_id)=
            (NEW.identity_scope_id,NEW.tenant_id,NEW.application_key,NEW.group_id)
          AND g.status=1 AND g.membership_scope_mode=2
          AND tm.membership_id=NEW.tenant_membership_id AND tm.status=1
          AND u.status=1 AND t.status=1
          AND rs.resource_scope_id=NEW.resource_scope_id AND rs.status=1
          AND rs.scope_model_version=NEW.scope_model_version
    ) THEN
        RAISE EXCEPTION USING ERRCODE = '23514',
            MESSAGE = 'An active exact scoped group, member and resource model are required.';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_guard_scoped_group_membership
BEFORE INSERT OR UPDATE ON identity_access.scoped_group_memberships
FOR EACH ROW EXECUTE FUNCTION identity_access.guard_scoped_group_membership();

CREATE TRIGGER trg_security_mutation_scoped_group_memberships
AFTER INSERT OR UPDATE OR DELETE ON identity_access.scoped_group_memberships
FOR EACH ROW EXECUTE FUNCTION identity_access.capture_security_mutation(
    'identity_scope_id','tenant_id','application_key','group_id',
    'tenant_membership_id','resource_scope_id','scope_model_version');
