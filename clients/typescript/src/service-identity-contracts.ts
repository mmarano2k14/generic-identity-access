/** Identifier-only service administration records. Lifecycle is not current eligibility. */
export interface IdentityServiceBoundary {
  readonly identityScopeId: string;
  readonly applicationKey: string;
  readonly servicePrincipalId: string;
}
export type IdentityServicePrincipalStatus = 1 | 2 | 3 | 4;
export type IdentityServiceKeyStatus = 1 | 2 | 3;
export type IdentityServiceAssignmentStatus = 1 | 2 | 3;
export interface IdentityServicePrincipalRecord extends IdentityServiceBoundary {
  readonly displayName: string;
  readonly status: IdentityServicePrincipalStatus;
  readonly version: number;
}
export interface IdentityServiceClientRecord extends IdentityServiceBoundary {
  readonly registrationId: string;
  readonly clientId: string;
  readonly status: IdentityServicePrincipalStatus;
  readonly version: number;
}
export interface IdentityServiceKeyRecord extends IdentityServiceBoundary {
  readonly registrationId: string;
  readonly keyId: string;
  readonly publicKeySha256: string;
  readonly notBefore: string;
  readonly expiresAt: string;
  readonly status: IdentityServiceKeyStatus;
  readonly version: number;
}
export interface IdentityServicePolicyCoordinates {
  readonly policyId: string;
  readonly policyVersion: number;
  readonly modelVersion: number;
  readonly resourceScopeId?: string | null;
}
export interface IdentityServiceAssignmentRecord extends IdentityServiceBoundary, IdentityServicePolicyCoordinates {
  readonly tenantId: string;
  readonly assignmentId: string;
  readonly status: IdentityServiceAssignmentStatus;
  readonly version: number;
}
export interface IdentityServiceTokenRecord extends IdentityServiceBoundary {
  readonly registrationId: string;
  readonly clientId: string;
  readonly tokenId: string;
  readonly keyId: string;
  readonly issuedAt: string;
  readonly expiresAt: string;
  readonly revokedAt: string | null;
}
export interface IdentityServiceSession extends IdentityServiceBoundary {
  readonly tokenId: string;
  readonly clientId: string;
  readonly expiresAt: string;
  readonly validatedAt: string;
}
export interface IdentityServiceTransition {
  readonly expectedStatus: number;
  readonly nextStatus: number;
  readonly expectedVersion: number;
}
export interface IdentityServicePage {
  readonly offset?: number;
  readonly limit?: number;
}
export interface IdentityServicePublicKeyRequest {
  readonly publicKeyDer: string;
  readonly notBefore: string;
  readonly expiresAt: string;
}
/** Secret-bearing issuance response. Keep server-side; never persist or log the bearer. */
export interface IdentityIssuedServiceToken {
  readonly accessToken: string;
  readonly tokenType: "Bearer";
  readonly tokenId: string;
  readonly expiresIn: number;
  readonly expiresAt: string;
}


/** Deployment-reviewed operation template metadata; never a grant. */
export interface IdentityServiceOperationMandateTemplate extends IdentityServiceBoundary {
  readonly mandateId: string;
  readonly mandateVersion: number;
  readonly clientId: string;
  readonly operationKey: string;
  readonly modelVersion: number;
  readonly manifestSha256: string;
  readonly tenantId: string;
  readonly resourceScopeId: string;
  readonly scopeType: string;
  readonly externalResourceId: string;
  readonly notBefore: string;
  readonly expiresAt: string | null;
}
export interface IdentityServiceOperationMandateHead extends IdentityServiceOperationMandateTemplate {
  readonly revision: number;
  readonly eventKind: "imported" | "activated" | "revoked";
  readonly recordedAt: string;
}
export interface IdentityServiceOperationMandateEntry {
  readonly template: IdentityServiceOperationMandateTemplate;
  readonly head: IdentityServiceOperationMandateHead | null;
}

/** Trusted consumer coordinates. Never build these from the check response. */
export type IdentityExactMandateTarget = Omit<IdentityServiceOperationMandateTemplate, "notBefore" | "expiresAt" | "manifestSha256">;
export type IdentityEffectiveMandateTarget = IdentityExactMandateTarget & {
  readonly policyId: string;
  readonly source: "Tenant" | "Exact";
  readonly manifestSha256: string;
  readonly resourceVersion: number;
};
interface IdentityOperationEvidence {
  readonly decision: "allowed";
  readonly auditEventId: string;
  readonly tokenId: string;
  readonly checkedAt: string;
  readonly tokenExpiresAt: string;
  readonly mandateExpiresAt: string | null;
}
export type IdentityExactMandateEvidence = IdentityExactMandateTarget & IdentityOperationEvidence & {
  readonly kind: "SERVICE_OPERATION_CHECK_V1";
};
export type IdentityEffectiveMandateEvidence = IdentityEffectiveMandateTarget & IdentityOperationEvidence & {
  readonly kind: "SERVICE_OPERATION_CHECK_V2";
  readonly parentRevision: number | null;
  readonly membershipRevision: number | null;
  readonly serviceRevision: number | null;
  readonly operationRevision: number | null;
  readonly directRevision: number | null;
};

export interface IdentityMandatePlanTarget {
  readonly planId: string;
  readonly tenant: string;
  readonly principal: string;
  readonly client: string;
  readonly stream: "parent" | "membership" | "operation" | "service";
  readonly action: "issue" | "renew" | "revoke" | "enroll" | "remove" | "exclude" | "clear" | "inherit" | "direct";
}
export interface IdentityMandateImpact {
  readonly resource: string;
  readonly operation: string;
  readonly expectedRevision: number;
  readonly before: "None" | "Exact" | "Tenant";
  readonly after: "None" | "Exact" | "Tenant";
  readonly reason: string;
  readonly serviceException: string | null;
  readonly operationException: string | null;
  readonly resourceVersion: number;
  readonly parentId: string | null;
  readonly parentVersion: number | null;
  readonly starts: string | null;
  readonly expires: string | null;
}
export interface IdentityMandateReview extends IdentityMandatePlanTarget {
  readonly digest: string;
  readonly resources: number;
  readonly added: number;
  readonly removed: number;
  readonly impacts: readonly IdentityMandateImpact[];
}
export interface IdentityMandateReviewResult {
  readonly approved: boolean;
  readonly review: IdentityMandateReview;
  readonly impact: "CANDIDATE_SELECTION_ONLY";
  readonly executionAuthority: "NOT_GRANTED";
}
