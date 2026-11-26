# Resent invitation activation — deployment and recovery runbook

Status: prepared for Human review; not executed on the VPS.
Incident and requirements: `.sdd/reviews/resend-invitation-version-sync-2026-11-21.md` and REQ-RS-001..005 in the invitation-lifecycle corrective spec.

## Symptom and verified cause

An invitee can open an invitation but receives a security-not-ready error when submitting a password. Global Auth readiness can still return HTTP 200. The inspected failure was a version mismatch: DMS SQL and Auth identity were at version 3, while the DMS Redis user projection remained at version 1 after two resends.

The fixed handler coordinates the account change and its authorization outbox. It does not alter the activation/version check. A successful email or globally healthy service does not prove an individual account is ready.

## Preconditions and safety

1. A Human reviewer approves the post-code review and the deployment/recovery window. Current local implementation approval is not that production approval.
2. Confirm the deployed artifact contains the fixed resend handler and is built from the reviewed source. Retain the old build for application rollback.
3. Back up both service databases and retain the existing protected configuration and key material through the operator's established process. Never include secrets in this report or upload diagnostic dumps to chat.
4. Keep operations scoped to the intended account/tenant, using a legitimate administrator with the existing originator/hierarchical permissions. Do not use the production databases as a disposable integration fixture.
5. Verify an account is still pending before a resend or repair. Do not overwrite a password, mark an invitation accepted, or submit an activation password on the invitee's behalf.
6. No schema migration, new dependency, frontend rebuild, Google credential change or certificate regeneration is required for this code correction.

## Capture a redacted baseline

Record the following without email addresses, invitation token/hash, password/hash, raw outbox payload, cookie, key or connection string:

- Account alias/non-PII correlation label.
- DMS SQL account authorization version, active flag, provisioning state and tenant/department membership.
- Auth identity version, active/ready flags, pending-operation presence and accepted/password-set booleans.
- Presence of a projected/published Auth `IdentityProvisioned` proof for that exact version.
- DMS and Auth Redis projection versions/complete/blocked flags, and global/tenant/department scope completeness/updating state.
- The exact deployed read-only `invitation-provisioning-ready` check result for the account/version.
- Service health and exception location. Do not interpret global readiness as account readiness.

## Deploy the correction

Use the existing reviewed backend release process. This local task has not uploaded, published or restarted the production service. Preserve server-specific settings and the identity/key-ring state. Confirm both identity and authorization outbox workers remain enabled after deploying the DMS backend.

If the production coordinator is missing or the caller identity is unavailable, the fixed handler fails closed; this is deliberate. Do not restore the previous direct-save fallback to make a resend appear successful.

## Supported recovery path A — legitimate resend after deploying the fix

This is the existing administrative resend workflow, not an ad-hoc Redis mutation. It has the external side effect of emailing a new invitation and requires the reviewed operator/user decision for the target account.

1. Confirm the pending account and the intended administrator/tenant scope. Respect the existing 120-second throttle.
2. Use the application's existing resend invitation action once after the fixed backend is deployed. The existing endpoint is `POST /api/invitations/{targetUserId}/resend`; prefer the admin interface instead of copying authentication tokens into shell commands.
3. The fixed handler commits the next user version, identity event, audit entry and authorization publication work under the existing coordinator. Normal asynchronous workers publish the DMS and Auth projections; they need not finish at the same instant.
4. Wait for convergence and verify the exact account provisioning check returns `ready`. If it remains unavailable, inspect the particular scope/identity/outbox proof; do not resend repeatedly or clear Redis.
5. Have the invitee use the latest email, choose their own password and submit activation. Never retrieve or print the invitation token.
6. Verify activation, login and intended role/scope. Record observation time and sanitized outcome. An HTTP 200 readiness response alone is not acceptance evidence.

This path advances the legitimate invitation/version lifecycle. If the operational requirement is to preserve the current invitation without sending a new email, use path B instead. This change does not redefine old-token invalidation behavior elsewhere in the invitation system.

## Supported recovery path B — preserve the current invitation

Use an approved operator entry point that invokes the existing guarded application authorization publication/recovery services from authoritative SQL. Relevant implementation is `AuthorizationMutationCoordinator` / `AuthorizationProjectionWriter`, or the guarded `SecurityRebuilder.RebuildAsync` flow with its real Auth recovery participant when a broader recovery is warranted.

No general-purpose public repair endpoint or operator CLI was added by this task. Selecting/implementing an operational entry point and its exact commands requires review before execution. Do not turn these type names into an unreviewed reflection script or direct Redis patch.

Important: a routine backend restart is not a proven repair. `SecurityRecoveryWorker.RecoverIfClosedAsync` returns immediately when global readiness already passes, even if an individual projection is stale. A deliberate recovery must maintain the existing fencing, leases, publication proofs, scope ownership and multi-service coordination; it can temporarily make security unavailable.

After authorized recovery, repeat the exact account check and let the invitee activate with the existing unexpired link. If the link has expired, use the fixed resend workflow under the normal rules.

## Failure handling and rollback

- Coordination fails before callback/commit: no email should be sent; inspect the returned security/pending error. Do not independently commit tracked mutations.
- A concurrent request receives an existing operation receipt without producing a new token: the fixed handler returns a pending error instead of inventing or emailing a token. Retry only through normal throttle/operation rules after inspecting the state.
- Publication is pending: preserve fail-closed activation and let existing workers/recovery handle the authoritative outbox. Do not manually mark events published or accounts ready.
- SMTP fails after commit: retain the committed audit/version/outbox; the existing business response contract is preserved. Diagnose delivery without logging sensitive SMTP details or tokens.
- Application deployment fails: roll back the retained application artifact only after compatibility review. Do not roll back user versions, erase Redis, or restore a whole database over later writes without a separate recovery decision.

## Verification matrix and completion record

| Check | Evidence required | This local task |
| --- | --- | --- |
| API compiles | Exact approved build result | PASS; 0 errors |
| Focused invitation regression | Test result, no hidden skips | PASS; 23 passed |
| Broader existing test project | Passed/failed/skipped counts | PASS; 1039 passed, 7 skipped, 0 failed |
| Real MySQL/Redis concurrent publication | Isolated integration fixture and reviewed command | Not executed |
| Production deployment | Reviewed release and deployed artifact evidence | Not executed |
| Existing-account repair | SQL/Auth/Redis version comparison and exact provisioning check | Not executed |
| User activation/login | Invitee performs activation and role/scope is checked | Not executed |

Keep the incident open until the relevant live checks are observed. Do not label a mock/InMemory coordinator test as cross-service end-to-end evidence. Remove temporary access keys after any later authorized investigation/recovery session.
