import { IdentityAccessMandateCodec as Mandates } from "./IdentityAccessMandateCodec.js";
import type { IdentityAdministrationContext } from "../admin-contracts.js";
import type {
  IdentityIssuedServiceToken, IdentityServiceAssignmentRecord, IdentityServiceAssignmentStatus,
  IdentityServiceBoundary, IdentityServiceClientRecord, IdentityServiceKeyRecord, IdentityServiceKeyStatus,
  IdentityServicePage, IdentityServicePolicyCoordinates, IdentityServicePrincipalRecord,
  IdentityServicePrincipalStatus, IdentityServicePublicKeyRequest, IdentityServiceSession,
  IdentityServiceTokenRecord, IdentityServiceTransition, IdentityServiceOperationMandateTemplate,
  IdentityServiceOperationMandateHead, IdentityServiceOperationMandateEntry,
  IdentityExactMandateTarget, IdentityEffectiveMandateTarget, IdentityExactMandateEvidence,
  IdentityEffectiveMandateEvidence, IdentityMandatePlanTarget, IdentityMandateReview, IdentityMandateReviewResult,
} from "../service-identity-contracts.js";
import { IdentityAccessClientError } from "../errors.js";
import { IdentityAccessHttpTransport } from "./IdentityAccessHttpTransport.js";
import { IdentityAccessPathBuilder } from "./IdentityAccessPathBuilder.js";
import { IdentityAccessValueCodec as V, type IdentityJsonObject } from "./IdentityAccessValueCodec.js";
import { IdentityAccessAdministrationTransport } from "./administration/IdentityAccessAdministrationTransport.js";

/** Separate machine authentication and human-governed service administration; no local authorization evaluator. */
export class IdentityAccessServiceIdentityClient {
  readonly #http: IdentityAccessHttpTransport;
  readonly #admin: IdentityAccessAdministrationTransport;
  constructor(transport: IdentityAccessHttpTransport) {
    this.#http = transport;
    this.#admin = new IdentityAccessAdministrationTransport(transport);
  }

  /** Server-side only. The caller signs a fresh assertion with its own protected key. No retries or key storage. */
  async issue(clientId: string, signedAssertion: string, signal?: AbortSignal): Promise<IdentityIssuedServiceToken> {
    const id = serviceClientId(clientId);
    const assertion = V.token(signedAssertion);
    if (assertion.length > 8192) throw new IdentityAccessClientError("configuration");
    const form = new URLSearchParams({
      grant_type: "client_credentials", client_id: id,
      client_assertion_type: "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
      client_assertion: assertion,
    });
    return this.#http.requestJson("connect/service-token", {
      method: "POST", acceptedStatuses: [200],
      headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: form.toString(),
      ...(signal === undefined ? {} : { signal }),
    }, value => {
      const row = V.object(value);
      const token = serviceBearer(V.text(row.access_token));
      const expiresIn = V.positiveInteger(row.expires_in);
      requireMatch(row.token_type === "Bearer" && expiresIn <= 300 && bearerClient(token) === id);
      return { accessToken: token, tokenType: "Bearer", tokenId: uuid(row.token_id),
        expiresIn, expiresAt: V.timestamp(row.expires_at) };
    });
  }

  /** Explicit V1 only. No downgrade, replay or cached authorization. */
  async checkExactMandate(issued: IdentityIssuedServiceToken, expected: IdentityExactMandateTarget,
    signal?: AbortSignal): Promise<IdentityExactMandateEvidence> {
    this.#http.requireHttps();
    const token = {...issued}, pins = {...expected}, bearer = serviceBearer(token.accessToken);
    if ("policyId" in pins || "source" in pins) throw new IdentityAccessClientError("configuration");
    Mandates.target(pins, token, bearerClient(bearer));
    const started = Date.now();
    return this.#http.requestJson("api/v1/service-identity/mandates/" + pins.mandateId + "/" + pins.mandateVersion + "/check", {
      method:"POST", acceptedStatuses:[200], headers:{Authorization:"Bearer " + bearer},
      ...(signal === undefined ? {} : {signal}),
    }, value => Mandates.proof(value, pins, token, started, 1));
  }

  /** Server-side V2 verification. No fallback to a different source or endpoint. */
  async checkEffectiveMandate(issued: IdentityIssuedServiceToken, expected: IdentityEffectiveMandateTarget,
    signal?: AbortSignal): Promise<IdentityEffectiveMandateEvidence> {
    this.#http.requireHttps();
    const token = {...issued}, pins = {...expected}, bearer = serviceBearer(token.accessToken);
    Mandates.target(pins, token, bearerClient(bearer));
    Mandates.effective(pins);
    const started = Date.now();
    return this.#http.requestJson("api/v2/service-identity/policies/" + pins.policyId + "/resources/" + pins.resourceScopeId + "/check", {
      method:"POST", acceptedStatuses:[200], headers:{Authorization:"Bearer " + bearer},
      ...(signal === undefined ? {} : {signal}),
    }, value => Mandates.proof(value, pins, token, started, 2));
  }

  async previewMandatePlan(context: IdentityAdministrationContext, target: IdentityMandatePlanTarget,
    signal?: AbortSignal): Promise<IdentityMandateReviewResult> {
    this.#http.requireHttps();
    requireHumanCredential(context);
    const pins = {...target};
    Mandates.plan(pins);
    return this.#admin.postAction(base(context) + "/mandate-plans/" + pins.planId + "/preview",
      context, value => Mandates.review(value, pins), signal);
  }

  async approveMandatePlan(context: IdentityAdministrationContext, preview: IdentityMandateReview,
    signal?: AbortSignal): Promise<IdentityMandateReviewResult> {
    this.#http.requireHttps();
    requireHumanCredential(context);
    Mandates.plan(preview);
    const reviewed = Mandates.review({approved:false, review:preview, impact:"CANDIDATE_SELECTION_ONLY",
      executionAuthority:"NOT_GRANTED"}, preview).review;
    return this.#admin.postJsonAction(base(context) + "/mandate-plans/" + reviewed.planId + "/approve",
      context, {expectedDigest:reviewed.digest}, value => Mandates.review(value, reviewed, reviewed), signal);
  }

  /** Online validation of the presented service bearer. Identity evidence is not a permission or execution lease. */
  async validate(accessToken: string, signal?: AbortSignal): Promise<IdentityServiceSession> {
    const token = serviceBearer(accessToken);
    return this.#http.requestJson("api/v1/service-identity/session", {
      method: "GET", acceptedStatuses: [200], headers: { Authorization: "Bearer " + token },
      ...(signal === undefined ? {} : { signal }),
    }, value => {
      const row = V.object(value);
      const clientId = serviceClientId(V.text(row.clientId));
      requireMatch(clientId === bearerClient(token));
      return { ...boundary(row), tokenId: uuid(row.tokenId), clientId,
        expiresAt: V.timestamp(row.expiresAt), validatedAt: V.timestamp(row.validatedAt) };
    });
  }

  /** The registry, rather than a host-specific plan, supplies the reviewed directory. */
  listMandates(context: IdentityAdministrationContext, principalId: string | null, page?: IdentityServicePage,
    signal?: AbortSignal): Promise<readonly IdentityServiceOperationMandateEntry[]> {
    const id = principalId === null ? null : V.uuid(principalId);
    const limit = page?.limit ?? 50;
    if (limit > 50) throw new IdentityAccessClientError("configuration");
    return this.#admin.get(base(context) + "/mandates" + paging(page) + (id === null ? "" : "&principalId=" + id),
      context, value => {
        const rows = V.array(value, entry => {
          const row = V.object(entry);
          const template = mandateTemplate(row.template, context);
          const head = row.head === null ? null : mandateHead(row.head, context, template.mandateId);
          requireMatch(id === null || template.servicePrincipalId === id);
          if (head) for (const k of ["mandateId","identityScopeId","applicationKey","servicePrincipalId","clientId","operationKey",
            "modelVersion","manifestSha256","tenantId","resourceScopeId","scopeType","externalResourceId"] as const)
            requireMatch(head[k] === template[k]);
          return {template, head};
        });
        requireMatch(rows.length <= limit && new Set(rows.map(row => row.template.mandateId)).size === rows.length);
        return rows;
      }, signal);
  }
  importMandate(context: IdentityAdministrationContext, mandateId: string, expectedVersion: number,
    signal?: AbortSignal): Promise<IdentityServiceOperationMandateHead> {
    const id = V.uuid(mandateId);
    return this.#admin.post(base(context) + "/mandates/" + id + "/import", context,
      { expectedVersion: V.version(expectedVersion) },
      row => { const h = mandateHead(row, context, id); requireMatch(h.eventKind === "imported" && h.revision === 1 && h.mandateVersion === expectedVersion); return h; }, signal);
  }
  revokeMandate(context: IdentityAdministrationContext, mandateId: string, expectedVersion: number, expectedRevision: number,
    signal?: AbortSignal): Promise<IdentityServiceOperationMandateHead> {
    const id = V.uuid(mandateId);
    return this.#admin.postJsonAction(base(context) + "/mandates/" + id + "/revoke", context,
      { expectedVersion: V.version(expectedVersion), expectedRevision: V.version(expectedRevision) },
      row => { const h = mandateHead(row, context, id); requireMatch(h.eventKind === "revoked" && h.revision === expectedRevision + 1 && h.mandateVersion === expectedVersion); return h; }, signal);
  }
  successorMandate(context: IdentityAdministrationContext, mandateId: string, expectedVersion: number, expectedRevision: number,
    durationMinutes: number | {validity:"limited"; expiresAt:string} | {validity:"permanent"}, signal?: AbortSignal): Promise<IdentityServiceOperationMandateHead> {
    const id = V.uuid(mandateId);
    if (typeof durationMinutes !== "number") {
      const choice = durationMinutes;
      if (!choice || (choice.validity !== "limited" && choice.validity !== "permanent") ||
          (choice.validity === "permanent" && Object.hasOwn(choice,"expiresAt")))
        throw new IdentityAccessClientError("configuration");
      const end = choice.validity === "limited" ? V.timestamp(choice.expiresAt) : null;
      if (end !== null && (!end.endsWith("Z") || Date.parse(end) % 60000 !== 0))
        throw new IdentityAccessClientError("configuration");
      return this.#admin.postJsonAction(base(context) + "/mandates/" + id + "/renew", context,
        { expectedVersion: V.version(expectedVersion), expectedRevision: V.version(expectedRevision),
          validity: choice.validity, ...(end === null ? {} : {expiresAt:end}) },
        row => {
          const h = mandateHead(row, context, id);
          requireMatch(h.eventKind === "activated" && h.revision === expectedRevision + 1 &&
            h.mandateVersion === expectedVersion + 1 && (end === null ? h.expiresAt === null :
              h.expiresAt !== null && Date.parse(h.expiresAt) === Date.parse(end)));
          return h;
        }, signal);
    }
    if (!Number.isSafeInteger(durationMinutes) || durationMinutes < 1 || durationMinutes > 1440)
      throw new IdentityAccessClientError("configuration");
    return this.#admin.postJsonAction(base(context) + "/mandates/" + id + "/successor", context,
      { expectedVersion: V.version(expectedVersion), expectedRevision: V.version(expectedRevision), durationMinutes },
      row => { const h = mandateHead(row, context, id); requireMatch(h.eventKind === "activated" && h.revision === expectedRevision + 1 && h.mandateVersion === expectedVersion + 1 && h.expiresAt !== null); return h; }, signal);
  }

  listPrincipals(context: IdentityAdministrationContext, page?: IdentityServicePage, signal?: AbortSignal): Promise<readonly IdentityServicePrincipalRecord[]> {
    return this.#admin.get(base(context) + "/principals" + paging(page), context,
      value => V.array(value, row => principal(row, context)), signal);
  }
  getPrincipal(context: IdentityAdministrationContext, principalId: string, signal?: AbortSignal): Promise<IdentityServicePrincipalRecord | null> {
    const id = V.uuid(principalId);
    return this.#admin.getNullable(base(context) + "/principals/" + id, context,
      row => principal(row, context, id), signal);
  }
  registerPrincipal(context: IdentityAdministrationContext, displayName: string, signal?: AbortSignal): Promise<IdentityServicePrincipalRecord> {
    return this.#admin.post(base(context) + "/principals", context, { displayName: V.nonEmpty(displayName) },
      row => principal(row, context), signal);
  }
  transitionPrincipal(context: IdentityAdministrationContext, principalId: string, transition: IdentityServiceTransition, signal?: AbortSignal): Promise<IdentityServicePrincipalRecord> {
    const id = V.uuid(principalId);
    return this.#admin.postJsonAction(base(context) + "/principals/" + id + "/transition", context,
      transitionBody(transition), row => principal(row, context, id), signal);
  }
  getClient(context: IdentityAdministrationContext, clientId: string, signal?: AbortSignal): Promise<IdentityServiceClientRecord | null> {
    const id = serviceClientId(clientId);
    return this.#admin.getNullable(clientPath(context, id), context, row => client(row, context, id), signal);
  }
  registerClient(context: IdentityAdministrationContext, clientId: string, signal?: AbortSignal): Promise<IdentityServiceClientRecord> {
    const id = serviceClientId(clientId);
    return this.#http.requestJson(clientPath(context, id) + "/register", {
      method: "POST", acceptedStatuses: [201], headers: IdentityAccessPathBuilder.credentialHeaders(context.credential),
      ...(signal === undefined ? {} : { signal }),
    }, row => client(row, context, id));
  }
  transitionClient(context: IdentityAdministrationContext, clientId: string, transition: IdentityServiceTransition, signal?: AbortSignal): Promise<IdentityServiceClientRecord> {
    const id = serviceClientId(clientId);
    return this.#admin.postJsonAction(clientPath(context, id) + "/transition", context,
      transitionBody(transition), row => client(row, context, id), signal);
  }
  getKey(context: IdentityAdministrationContext, clientId: string, keyId: string, signal?: AbortSignal): Promise<IdentityServiceKeyRecord | null> {
    const id = V.uuid(keyId);
    return this.#admin.getNullable(clientPath(context, clientId) + "/keys/" + id, context,
      row => key(row, context, clientId, id), signal);
  }
  registerKey(context: IdentityAdministrationContext, clientId: string, request: IdentityServicePublicKeyRequest, signal?: AbortSignal): Promise<IdentityServiceKeyRecord> {
    return this.#admin.post(clientPath(context, clientId) + "/keys", context, {
      publicKeyDer: V.nonEmpty(request.publicKeyDer), notBefore: V.timestamp(request.notBefore), expiresAt: V.timestamp(request.expiresAt),
    }, row => key(row, context, clientId), signal);
  }
  transitionKey(context: IdentityAdministrationContext, clientId: string, keyId: string, transition: IdentityServiceTransition, signal?: AbortSignal): Promise<IdentityServiceKeyRecord> {
    const id = V.uuid(keyId);
    return this.#admin.postJsonAction(clientPath(context, clientId) + "/keys/" + id + "/transition", context,
      transitionBody(transition), row => key(row, context, clientId, id), signal);
  }
  listAssignments(context: IdentityAdministrationContext, principalId: string, tenantId: string, page?: IdentityServicePage, signal?: AbortSignal): Promise<readonly IdentityServiceAssignmentRecord[]> {
    return this.#admin.get(assignmentPath(context, principalId, tenantId) + paging(page), context,
      value => V.array(value, row => assignment(row, context, principalId, tenantId)), signal);
  }
  getAssignment(context: IdentityAdministrationContext, principalId: string, tenantId: string, assignmentId: string,
    coordinates: IdentityServicePolicyCoordinates, signal?: AbortSignal): Promise<IdentityServiceAssignmentRecord | null> {
    const id = V.uuid(assignmentId);
    const query = new URLSearchParams({ policyId: V.uuid(coordinates.policyId),
      policyVersion: String(V.version(coordinates.policyVersion)), modelVersion: String(V.version(coordinates.modelVersion)) });
    if (coordinates.resourceScopeId != null) query.set("resourceScopeId", V.uuid(coordinates.resourceScopeId));
    return this.#admin.getNullable(assignmentPath(context, principalId, tenantId) + "/" + id + "?" + query.toString(),
      context, row => assignment(row, context, principalId, tenantId, id), signal);
  }
  registerAssignment(context: IdentityAdministrationContext, principalId: string, tenantId: string,
    coordinates: IdentityServicePolicyCoordinates, signal?: AbortSignal): Promise<IdentityServiceAssignmentRecord> {
    return this.#admin.post(assignmentPath(context, principalId, tenantId), context, policyBody(coordinates),
      row => assignment(row, context, principalId, tenantId), signal);
  }
  transitionAssignment(context: IdentityAdministrationContext, observed: IdentityServiceAssignmentRecord,
    nextStatus: IdentityServiceAssignmentStatus, signal?: AbortSignal): Promise<IdentityServiceAssignmentRecord> {
    requireMatch(observed.identityScopeId === V.uuid(context.identityScopeId) &&
      observed.applicationKey === V.slug(context.applicationKey));
    const id = V.uuid(observed.assignmentId);
    return this.#admin.postJsonAction(assignmentPath(context, observed.servicePrincipalId, observed.tenantId) +
      "/" + id + "/transition", context, { ...policyBody(observed), ...transitionBody({
        expectedStatus: observed.status, nextStatus, expectedVersion: observed.version,
      }) }, row => assignment(row, context, observed.servicePrincipalId, observed.tenantId, id), signal);
  }
  listTokens(context: IdentityAdministrationContext, clientId: string, page?: IdentityServicePage, signal?: AbortSignal): Promise<readonly IdentityServiceTokenRecord[]> {
    return this.#admin.get(clientPath(context, clientId) + "/tokens" + paging(page), context,
      value => V.array(value, row => tokenRecord(row, context, clientId)), signal);
  }
  getToken(context: IdentityAdministrationContext, clientId: string, tokenId: string, signal?: AbortSignal): Promise<IdentityServiceTokenRecord | null> {
    const id = V.uuid(tokenId);
    return this.#admin.getNullable(clientPath(context, clientId) + "/tokens/" + id, context,
      row => tokenRecord(row, context, clientId, id), signal);
  }
  revokeToken(context: IdentityAdministrationContext, clientId: string, tokenId: string, signal?: AbortSignal): Promise<IdentityServiceTokenRecord> {
    const id = V.uuid(tokenId);
    return this.#admin.postAction(clientPath(context, clientId) + "/tokens/" + id + "/revoke", context, value => {
      const row = tokenRecord(value, context, clientId, id);
      requireMatch(row.revokedAt !== null);
      return row;
    }, signal);
  }
}

function requireHumanCredential(context: IdentityAdministrationContext): void {
  const credential = context.credential;
  const value = credential.kind === "bearer" ? credential.accessToken : credential.sessionToken;
  if (/^sat1_/iu.test(V.token(value))) throw new IdentityAccessClientError("configuration");
}
function requireMatch(condition: boolean): void {
  if (!condition) throw new IdentityAccessClientError("protocol");
}
function uuid(value: unknown): string {
  const id = V.uuid(V.text(value));
  requireMatch(id !== "00000000-0000-0000-0000-000000000000");
  return id;
}
function serviceClientId(value: string): string {
  const id = V.clientId(value);
  if (!/^svc-[0-9a-f]{32}$/u.test(id) || id === "svc-" + "0".repeat(32))
    throw new IdentityAccessClientError("configuration");
  return id;
}
function serviceBearer(value: string): string {
  const token = V.token(value);
  if (!/^sat1_[0-9a-f]{32}\.[A-Za-z0-9_-]{43}$/u.test(token))
    throw new IdentityAccessClientError("configuration");
  return token;
}
function bearerClient(token: string): string { return serviceClientId("svc-" + token.slice(5, 37)); }
function base(context: IdentityAdministrationContext): string {
  return IdentityAccessPathBuilder.administrationBasePath(context) + "/service-identity";
}
function clientPath(context: IdentityAdministrationContext, id: string): string {
  return base(context) + "/clients/" + serviceClientId(id);
}
function assignmentPath(context: IdentityAdministrationContext, principalId: string, tenantId: string): string {
  return base(context) + "/principals/" + V.uuid(principalId) + "/tenants/" + V.uuid(tenantId) + "/assignments";
}
function paging(page?: IdentityServicePage): string {
  const offset = page?.offset ?? 0, limit = page?.limit ?? 50;
  if (!Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(limit) || limit < 1 || limit > 200)
    throw new IdentityAccessClientError("configuration");
  return "?offset=" + offset + "&limit=" + limit;
}
function transitionBody(t: IdentityServiceTransition): IdentityJsonObject {
  return { expectedStatus: V.version(t.expectedStatus), nextStatus: V.version(t.nextStatus), expectedVersion: V.version(t.expectedVersion) };
}
function policyBody(p: IdentityServicePolicyCoordinates): IdentityJsonObject {
  return { policyId: V.uuid(p.policyId), policyVersion: V.version(p.policyVersion),
    modelVersion: V.version(p.modelVersion), resourceScopeId: p.resourceScopeId == null ? null : V.uuid(p.resourceScopeId) };
}
function boundary(row: IdentityJsonObject, context?: IdentityAdministrationContext, id?: string): IdentityServiceBoundary {
  const result = { identityScopeId: uuid(row.identityScopeId), applicationKey: V.slug(V.text(row.applicationKey)),
    servicePrincipalId: uuid(row.servicePrincipalId) };
  if (context) requireMatch(result.identityScopeId === V.uuid(context.identityScopeId) &&
    result.applicationKey === V.slug(context.applicationKey));
  if (id) requireMatch(result.servicePrincipalId === V.uuid(id));
  return result;
}
function principalStatus(value: unknown): IdentityServicePrincipalStatus {
  if (value !== 1 && value !== 2 && value !== 3 && value !== 4) throw new IdentityAccessClientError("protocol");
  return value;
}
function shortStatus(value: unknown): IdentityServiceKeyStatus {
  if (value !== 1 && value !== 2 && value !== 3) throw new IdentityAccessClientError("protocol");
  return value;
}
function principal(value: unknown, context: IdentityAdministrationContext, id?: string): IdentityServicePrincipalRecord {
  const r = V.object(value);
  return { ...boundary(r, context, id), displayName: V.text(r.displayName), status: principalStatus(r.status), version: V.positiveInteger(r.version) };
}
function client(value: unknown, context: IdentityAdministrationContext, id: string): IdentityServiceClientRecord {
  const r = V.object(value);
  const registrationId = uuid(r.registrationId), clientId = serviceClientId(V.text(r.clientId));
  requireMatch(clientId === serviceClientId(id) && clientId === "svc-" + registrationId.replaceAll("-", ""));
  return { ...boundary(r, context), registrationId, clientId, status: principalStatus(r.status), version: V.positiveInteger(r.version) };
}
function key(value: unknown, context: IdentityAdministrationContext, clientId: string, id?: string): IdentityServiceKeyRecord {
  const r = V.object(value), registrationId = uuid(r.registrationId), keyId = uuid(r.keyId);
  requireMatch(serviceClientId(clientId) === "svc-" + registrationId.replaceAll("-", "") &&
    (id === undefined || keyId === V.uuid(id)));
  return { ...boundary(r, context), registrationId, keyId, publicKeySha256: V.sha256(r.publicKeySha256),
    notBefore: V.timestamp(r.notBefore), expiresAt: V.timestamp(r.expiresAt), status: shortStatus(r.status), version: V.positiveInteger(r.version) };
}
function assignment(value: unknown, context: IdentityAdministrationContext, principalId: string, tenantId: string, id?: string): IdentityServiceAssignmentRecord {
  const r = V.object(value), observedTenant = uuid(r.tenantId), assignmentId = uuid(r.assignmentId);
  requireMatch(observedTenant === V.uuid(tenantId) && (id === undefined || assignmentId === V.uuid(id)));
  return { ...boundary(r, context, principalId), tenantId: observedTenant, assignmentId, policyId: uuid(r.policyId),
    policyVersion: V.positiveInteger(r.policyVersion), modelVersion: V.positiveInteger(r.modelVersion),
    resourceScopeId: r.resourceScopeId == null ? null : uuid(r.resourceScopeId), status: shortStatus(r.status), version: V.positiveInteger(r.version) };
}
function tokenRecord(value: unknown, context: IdentityAdministrationContext, clientId: string, id?: string): IdentityServiceTokenRecord {
  const r = V.object(value), registrationId = uuid(r.registrationId), tokenId = uuid(r.tokenId), observedClient = serviceClientId(V.text(r.clientId));
  requireMatch(observedClient === serviceClientId(clientId) && observedClient === "svc-" + registrationId.replaceAll("-", "") &&
    (id === undefined || tokenId === V.uuid(id)));
  return { ...boundary(r, context), registrationId, clientId: observedClient, tokenId, keyId: uuid(r.keyId),
    issuedAt: V.timestamp(r.issuedAt), expiresAt: V.timestamp(r.expiresAt), revokedAt: r.revokedAt == null ? null : V.timestamp(r.revokedAt) };
}


function mandateTemplate(value: unknown, context: IdentityAdministrationContext): IdentityServiceOperationMandateTemplate {
  const r = V.object(value);
  const result = {
    ...boundary(r, context), mandateId: uuid(r.mandateId), mandateVersion: V.positiveInteger(r.mandateVersion),
    clientId: serviceClientId(V.text(r.clientId)), operationKey: V.slug(V.text(r.operationKey)),
    modelVersion: V.positiveInteger(r.modelVersion), manifestSha256: V.sha256(r.manifestSha256),
    tenantId: uuid(r.tenantId), resourceScopeId: uuid(r.resourceScopeId), scopeType: V.slug(V.text(r.scopeType)),
    externalResourceId: V.text(r.externalResourceId), notBefore: V.timestamp(r.notBefore),
    expiresAt: r.expiresAt === null ? null : V.timestamp(r.expiresAt),
  };
  requireMatch(result.expiresAt === null || Date.parse(result.expiresAt) > Date.parse(result.notBefore));
  return result;
}
function mandateHead(value: unknown, context: IdentityAdministrationContext, expectedId: string): IdentityServiceOperationMandateHead {
  const r = V.object(value);
  const template = mandateTemplate(r, context);
  const eventKind = r.eventKind;
  if (eventKind !== "imported" && eventKind !== "activated" && eventKind !== "revoked")
    throw new IdentityAccessClientError("protocol");
  requireMatch(template.mandateId === expectedId && (eventKind !== "activated" || V.positiveInteger(r.revision) > 1));
  return { ...template, revision: V.positiveInteger(r.revision), eventKind, recordedAt: V.timestamp(r.recordedAt) };
}
