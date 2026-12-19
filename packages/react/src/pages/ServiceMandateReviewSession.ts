import type { GenericIdentityServiceMandateGovernance } from "@generic-identity/auth";
import type { IdentityMandatePlanTarget, IdentityMandateReview, IdentityMandateReviewResult } from "@generic-identity/contracts";

export type ReviewState =
  | { phase: "idle" | "loading" | "approved" | "conflict" | "failed" | "uncertain" | "denied" }
  | { phase: "review" | "saving"; review: IdentityMandateReview; confirmed: boolean };

export type ReviewActions = Pick<GenericIdentityServiceMandateGovernance, "preview"> &
  Partial<Pick<GenericIdentityServiceMandateGovernance, "approve">>;

function matches(result: IdentityMandateReviewResult, plan: IdentityMandatePlanTarget, approved: boolean) {
  const r = result.review;
  return result.approved === approved && result.executionAuthority === "NOT_GRANTED" &&
    result.impact === "CANDIDATE_SELECTION_ONLY" && r.planId === plan.planId && r.tenant === plan.tenant &&
    r.principal === plan.principal && r.client === plan.client && r.stream === plan.stream && r.action === plan.action &&
    /^[A-F0-9]{64}$/u.test(r.digest) && r.impacts.length > 0;
}

/** One mounted plan. No background requests, persisted approvals or automatic retries. */
export class ServiceMandateReviewSession {
  private state: ReviewState = {phase:"idle"};
  private readonly listeners = new Set<() => void>();
  private readonly plan: IdentityMandatePlanTarget;
  private readonly actions: ReviewActions;
  private readonly writable: boolean;

  constructor(plan: IdentityMandatePlanTarget, actions: ReviewActions, writable: boolean) {
    this.plan = Object.freeze({...plan});
    this.actions = actions;
    this.writable = writable;
  }
  snapshot = () => this.state;
  subscribe = (notify: () => void) => {
    this.listeners.add(notify);
    return () => { this.listeners.delete(notify); };
  };
  private update(next: ReviewState) {
    this.state = next;
    for (const notify of this.listeners) notify();
  }
  async preview() {
    if (this.state.phase === "loading" || this.state.phase === "saving" || this.state.phase === "uncertain") return;
    this.update({phase:"loading"});
    try {
      const result = await this.actions.preview(this.plan);
      if (!matches(result,this.plan,false)) throw new Error();
      this.update({phase:"review",review:result.review,confirmed:false});
    } catch (error) {
      const status = (error as {httpStatus?:number} | null)?.httpStatus;
      this.update({phase:status === 401 || status === 403 ? "denied" : "failed"});
    }
  }
  confirm(checked: boolean) {
    if (this.writable && this.actions.approve && this.state.phase === "review")
      this.update({...this.state,confirmed:checked});
  }
  async approve() {
    const current = this.state;
    if (!this.writable || !this.actions.approve || current.phase !== "review" || !current.confirmed) return;
    this.update({...current,phase:"saving"});
    try {
      const result = await this.actions.approve(current.review);
      if (!matches(result,this.plan,true) || result.review.digest !== current.review.digest) throw new Error();
      this.update({phase:"approved"});
    } catch (error) {
      const status = (error as {httpStatus?:number} | null)?.httpStatus;
      this.update({phase:status === 409 ? "conflict" : status === 401 || status === 403 ? "denied" : "uncertain"});
    }
  }
}
