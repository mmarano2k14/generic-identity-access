import { IdentityAccessClient } from "@identity-access/client";
import type {
  IdentityMandatePlanTarget, IdentityMandateReview, IdentityAccessClientOptions, IdentityAccessServiceIdentityClient, IdentityAdministrationContext,
  IdentityServiceAssignmentRecord, IdentityServiceAssignmentStatus, IdentityServicePage,
  IdentityServicePolicyCoordinates, IdentityServicePublicKeyRequest, IdentityServiceTransition,
} from "@identity-access/client";

export type GenericIdentityServiceIdentityClient = IdentityAccessServiceIdentityClient;
export type { IdentityIssuedServiceToken } from "@identity-access/client";

/** Creates the dedicated service client using the same proven transport; sign assertions outside this SDK. */
export function createServiceIdentityClient(options: IdentityAccessClientOptions): GenericIdentityServiceIdentityClient {
  return new IdentityAccessClient(options).serviceIdentity;
}

/**
 * Human administration callbacks. Keep the bound credential on the trusted host/server.
 * The reusable React page receives only callbacks and safe record metadata, never a service assertion or bearer.
 * In a server-rendered host, expose the callbacks through that host's authenticated server actions.
 */
export function bindServiceIdentityAdministration(client: GenericIdentityServiceIdentityClient, context: IdentityAdministrationContext) {
  return {
    listPrincipals: (page?: IdentityServicePage) => client.listPrincipals(context, page),
    registerPrincipal: (displayName: string) => client.registerPrincipal(context, displayName),
    transitionPrincipal: (id: string, change: IdentityServiceTransition) => client.transitionPrincipal(context, id, change),
    getClient: (id: string) => client.getClient(context, id),
    registerClient: (id: string) => client.registerClient(context, id),
    transitionClient: (id: string, change: IdentityServiceTransition) => client.transitionClient(context, id, change),
    getKey: (id: string, keyId: string) => client.getKey(context, id, keyId),
    registerKey: (id: string, request: IdentityServicePublicKeyRequest) => client.registerKey(context, id, request),
    transitionKey: (id: string, keyId: string, change: IdentityServiceTransition) => client.transitionKey(context, id, keyId, change),
    listAssignments: (principalId: string, tenantId: string, page?: IdentityServicePage) =>
      client.listAssignments(context, principalId, tenantId, page),
    registerAssignment: (principalId: string, tenantId: string, coordinates: IdentityServicePolicyCoordinates) =>
      client.registerAssignment(context, principalId, tenantId, coordinates),
    transitionAssignment: (observed: IdentityServiceAssignmentRecord, status: IdentityServiceAssignmentStatus) =>
      client.transitionAssignment(context, observed, status),
    listTokens: (id: string, page?: IdentityServicePage) => client.listTokens(context, id, page),
    revokeToken: (id: string, tokenId: string) => client.revokeToken(context, id, tokenId),
  };
}

export type GenericIdentityServiceIdentityAdministration = ReturnType<typeof bindServiceIdentityAdministration>;


/** Registry-backed operation mandate administration, using the same human credential boundary. */
export function bindServiceOperationMandateAdministration(client: GenericIdentityServiceIdentityClient, context: IdentityAdministrationContext) {
  return {
    list: (principalId: string | null, offset: number, limit: number) => client.listMandates(context, principalId, {offset, limit}),
    import: (id: string, version: number) => client.importMandate(context, id, version),
    revoke: (id: string, version: number, revision: number) => client.revokeMandate(context, id, version, revision),
    successor: (id: string, version: number, revision: number, durationMinutes: Parameters<GenericIdentityServiceIdentityClient["successorMandate"]>[4]) =>
      client.successorMandate(context, id, version, revision, durationMinutes),
  };
}
export type GenericIdentityServiceOperationMandateAdministration = ReturnType<typeof bindServiceOperationMandateAdministration>;

/** Bind only trusted human administration. Never send the credential to the view. */
export function bindServiceMandateGovernance(client: GenericIdentityServiceIdentityClient, context: IdentityAdministrationContext) {
  return {
    preview: (target: IdentityMandatePlanTarget) => client.previewMandatePlan(context, target),
    approve: (review: IdentityMandateReview) => client.approveMandatePlan(context, review),
  };
}
export type GenericIdentityServiceMandateGovernance = ReturnType<typeof bindServiceMandateGovernance>;
