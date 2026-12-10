-- SI-05a2: terminal token revocation evidence, reusing the existing mutation ledger.
-- No backfill or alteration of retained token metadata, and no change to issuance.
-- The existing 0032 BEFORE guard permits only the first revoked_at transition.
CREATE TRIGGER trg_security_mutation_service_token_revocation
AFTER UPDATE ON identity_access.service_access_tokens
FOR EACH ROW
WHEN (OLD.revoked_at IS NULL AND NEW.revoked_at IS NOT NULL)
EXECUTE FUNCTION identity_access.capture_security_mutation(
    'identity_scope_id', 'application_key', 'service_principal_id',
    'client_registration_id', 'token_id');

-- Stable bounded administrative listing of one retained logical client placement.
CREATE INDEX ix_service_token_administration_listing
    ON identity_access.service_access_tokens
       (identity_scope_id, application_key, service_principal_id, client_registration_id,
        issued_at DESC, token_id);
