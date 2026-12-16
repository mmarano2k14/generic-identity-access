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
