# Resent invitation activation: investigation and execution preflight

- Date: 2026-11-21 (Asia/Saigon).
- Feature: existing `user-lifecycle/invitation-lifecycle`; no new feature is invented.
- Initial preflight outcome: `CONFIGURATION GAP`; subsequently resolved for the scoped local implementation by ManhNT's explicit review below. Production repair and runtime integration are not covered by that resolution.
- User intent: execute the resend/activation bug fix and document work according to the AI-agent guide and workflow.
- This document records evidence and a reviewable proposal. It does not approve itself, issue an execution grant, authorize a deployment, or claim that a fix has been applied.

## Intent and definition of done

Resending an invitation must not leave the authoritative account version ahead of the document authorization projection used during activation. After legitimate publication completes, the invitee can set their own password and sign in with the originally assigned permissions. Transient publication failure must remain fail-closed and recover without falsifying account state.

Completion requires code and regression evidence, reviewed repair of existing affected projections, and an invitee-performed activation test. The implementation must retain authorization ownership, active-account restrictions, the 120-second resend restriction, audit behavior, invitation privacy, and existing API contracts.

## Observed incident evidence

Read-only investigation of the deployed services established:

| Check | Observed result |
| --- | --- |
| Authentication and document services | Both running |
| Auth `/health/ready`, using an authorized internal client certificate | HTTP 200 |
| Public HTTPS frontend | HTTP 200 |
| Affected account: DMS `AuthorizationVersion` | 3 |
| Affected account: Auth identity version | 3 |
| Affected account: Redis DMS user projection version | 1 |
| Auth identity projection | Version 3, complete, not blocked, awaiting activation |
| Auth identity provisioning outbox | Versions 1, 2, and 3 projected and published |
| DMS identity provisioning outbox | Versions 1, 2, and 3 published |
| Audit history | Two successful invitation resends |
| Latest invitation | Unaccepted and unexpired at inspection |
| Password | Not set; activation did not reach password persistence |

The deployed activation stack identifies `RedisProvisioningReadiness.AssertReadyAsync` and `AcceptInvitationCommandHandler`'s pre-password provisioning check. Running the deployed read-only provisioning Lua check returned `unavailable` for the affected account. Global and tenant scopes were complete and not updating.

No email addresses, user IDs, invitation tokens, password hashes, credentials, private keys, or connection-string values are included in this report.

The deployed and local `ResendInvitationCommandHandler.cs` SHA-256 both matched:

`e0d84ec1e6ca02e5d754352a4396ac1e44cdd37b2abd1fcb50396c2d1db87883`.

The temporary SSH investigation key was removed from the server and its private/public local key files were removed after the investigation. No service configuration, application data, or security projection was changed during diagnosis. Continued server access must be established separately; no retained access is assumed.

## Root cause and existing contract

1. `src/CleanArchCqrs.Application/Features/Invitations/Commands/ResendInvitation/ResendInvitationCommandHandler.cs` increments `User.AuthorizationVersion`, calls the invitation issuer, adds an audit entry, and saves directly.
2. Its injected `IAuthorizationMutationCoordinator` is assigned but never invoked.
3. `InvitationIssuer` and `IdentitySync` enqueue the new identity version; `IdentityProvisioningWorker` publishes it to Auth.
4. The direct save does not enqueue the corresponding authorization-scope publication. The DMS Redis projection can remain at the old version.
5. `CloudDms.Auth.Infrastructure/Security/RedisProvisioningReadiness.cs` requires the DMS user projection version to equal the Auth identity version. The comparison correctly fails closed.
6. `CloudDms.Auth.Application/Features/Invitations/AcceptInvitationCommandHandler.cs` checks that condition before assigning a password or accepting the invitation.

Existing implementation references:

- `src/CleanArchCqrs.Application/Common/Services/IdentitySync.cs`
- `src/CleanArchCqrs.Application/Common/Services/InvitationIssuer.cs`
- `src/CleanArchCqrs.Infrastructure/Security/AuthorizationMutationCoordinator.cs`
- `src/CleanArchCqrs.Infrastructure/Security/AuthorizationProjectionWriter.cs`
- `src/CleanArchCqrs.Infrastructure/Workers/IdentityProvisioningWorker.cs`
- `src/CloudDms.Auth.Infrastructure/Security/RedisProvisioningReadiness.cs`
- `src/CloudDms.Auth.Application/Features/Invitations/AcceptInvitationCommandHandler.cs`

The defect is in resend synchronization, not Google OAuth, SMTP delivery, the upload metadata migration, or password complexity. The Auth readiness/version guard must not be weakened.

## Workflow preflight

Read: `AGENTS.md`, `CLAUDE.md`, `CONSTITUTION.md`, `ARCHITECTURE.md`, `SECURITY.md`, `docs/claude-code-project-guide.md`, `.agents/skills/add-execute/SKILL.md`, `.agents/skills/_shared/ai-review-protocol.md`, `.agents/skills/_shared/architecture-profile-protocol.md`, and the existing invitation feature context/spec/plan.

| Required execution evidence | Checkout state | Disposition |
| --- | --- | --- |
| `.sdd/shared_context.md` | Absent | Ownership and execution route cannot be resolved |
| Canonical `Project Ownership` and `Agent Execution` | No corresponding persisted source available | Do not infer `solo`, `team`, `direct`, or `orchestrated` |
| `.sdd/architecture-profile.md` | Absent; absence explicitly documented in `docs/claude-code-project-guide.md` | No approved profile or exact verification-command binding |
| `.sdd/constraints/{global,business,safety}.md` | Absent with the shared profile files | Do not invent constraints or mark them reviewed |
| Invitation feature `CONTEXT.md`, `SPEC.md`, `PLAN.md` | Present | Existing scope identified; no unrelated lifecycle changes proposed |
| Invitation feature `PLAN.md` Human Final Review | PENDING | Not implementation-ready |
| Invitation feature `TASKS.md` | Absent | No approved task boundary or execution record |
| Frozen contract/execution checkpoint | Not available for this correction | Must be recorded before implementation |
| Execution grant | Not issued or consumed | Preflight has not passed |
| Runtime identity/enforcement | UNVERIFIED | Tool availability is not a host-controlled identity/enforcement claim |

The conversation authorizes pursuing the fix. It does not supply the missing canonical settings or a persisted Human Final Review. Under the workflow specifically requested by the user, no implementation edit, test/build command, account repair, or deployment has been executed in this turn.

## Proposed scope for review

### T001: Specify the correction and execution boundary

Update the existing invitation feature artifacts to describe coordinated resend publication, eventual convergence, and fail-closed activation. Record the current incident, task dependencies, exact checks, and recovery boundary. Preserve unrelated cancel/offboard behavior and do not claim the older invitation spec accurately describes all current SSO internals.

Proposed documentation boundary:

- `.sdd/features/user-lifecycle/invitation-lifecycle/CONTEXT.md`
- `.sdd/features/user-lifecycle/invitation-lifecycle/SPEC.md`
- `.sdd/features/user-lifecycle/invitation-lifecycle/PLAN.md`
- `.sdd/features/user-lifecycle/invitation-lifecycle/TASKS.md`
- This review and a subsequent post-code review in `.sdd/reviews/`.

Missing project-level settings/profile/constraints require an authorized Human disposition before execution. Do not fabricate historical approvals or silently rewrite governance to pass preflight.

### T002: Correct resend publication and add regression coverage

Proposed implementation boundary:

- `src/CleanArchCqrs.Application/Features/Invitations/Commands/ResendInvitation/ResendInvitationCommandHandler.cs`
- `tests/CleanArchCqrs.Tests/Invitations/InvitationLifecycleTests.cs`
- `tests/CloudDms.IntegrationTests/Invitations/ResendInvitationActivationTests.cs` (new, only if its runtime/test binding is reviewed).

Proposed behavior:

1. Keep scope/role, activated-account, and resend throttling checks.
2. Route the resend mutation through the existing authorization coordinator using the correct tenant/global scope and initiating identity.
3. Persist the version change, identity provisioning event, and audit entry under the coordinator-owned transaction. Do not retain a pre-coordinator save that can commit the version increment independently.
4. Use the existing authorization outbox/projection publisher for convergence; do not directly write Redis or add a second publication mechanism.
5. Send the email only after the coordinated database mutation commits. Do not send a token for a failed or rolled-back mutation. Preserve the existing email-failure contract unless a separately reviewed requirement changes it.
6. Keep activation's version and readiness guards unchanged.
7. Review concurrent resends and retry/idempotency behavior; do not treat a mock-only test as proof of MySQL/Redis transaction behavior.

No schema migration, dependency, frontend/API contract, password rule, security guard, or default runtime-configuration change is proposed.

Required tests:

- An allowed resend invokes the correct coordinator scope and caller identity.
- Mutation/issuer/audit persistence takes place within the coordinator callback; no email precedes successful commit.
- A second allowed resend after the throttle interval publishes the next version without leaving a stale DMS projection.
- Activation's existing provisioning check passes only after DMS and Auth publication converge.
- Failed coordination/publication stays fail-closed, does not send a false-success invitation, and follows the existing recovery semantics without changing password/accepted flags manually.
- Existing IDOR/scope rejection, active-account rejection, rate limit, and email-failure behavior regressions remain covered.
- At least one real MySQL/Redis or existing integration-harness test covers version convergence; no claim of end-to-end coverage from in-memory persistence or mocked Redis alone.

### T003: Recovery runbook and live verification

Proposed documentation boundary:

- `docs/runbooks/resend-invitation-version-sync-recovery.md` (new).
- Post-code review/action records in `.sdd/reviews/` and the feature task record.

The recovery mechanism and exact operational commands must be reviewed separately before executing against the VPS. Prefer existing authorization publication/recovery services that rebuild authoritative projections from SQL and maintain their guards. No public repair endpoint is assumed to exist.

Runbook requirements:

1. Back up DMS/Auth databases and retain the previous application build.
2. Inventory affected records by stable, non-PII identifiers and compare SQL versions, Auth publication evidence, and DMS Redis projection versions.
3. Select the supported coordinator/publication/recovery entry point after verifying its deployed behavior. A simple restart is not a sufficient recovery claim: `SecurityRecoveryWorker` skips recovery when global readiness already passes.
4. Preserve invitations, account roles, identity counters, and token confidentiality. No direct `SET ready`, version decrement, arbitrary Redis edits, `FLUSHALL`, database deletion, or resend loop.
5. After repair, execute the exact deployed read-only provisioning check and verify it returns `ready`.
6. The invitee enters their own password. Do not retrieve invitation tokens, submit a password for them, or claim activation success without observing it.
7. Verify role/scope and login, then remove any temporary access key.

The earlier investigation's SSH key was removed. Live repair is not silently included in local-code authorization or considered possible without current access and a reviewed maintenance boundary.

## Proposed verification commands — NOT approved or executed

Repository evidence: `tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj` references .NET 8, xUnit, FluentAssertions, Moq, EF InMemory, and the existing backend projects. Historical feature task records reference the test projects below. This evidence establishes that they exist, not that the missing Architecture Profile approved these exact invocations.

Candidate commands for Human review and subsequent inclusion in the Architecture Profile/task boundary:

```text
dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore --filter FullyQualifiedName~InvitationLifecycleTests
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore
```

Integration command/environment: unresolved; do not invent a filter, fixture, database reset, credential source, or claim that the production VPS is a disposable integration fixture.

None of these proposed verification commands has been run. Missing dependency assets, locked binaries, failing unrelated tests, or a required restore must be recorded rather than worked around by silently widening the command boundary.

Additional harness evidence: `tests/CloudDms.IntegrationTests/Support/MySqlFixture.cs`, `Support/RedisFixture.cs`, and the integration project's references to both Auth and DMS already exist. Existing Auth invitation unit tests replace provisioning readiness with an always-ready fake; those tests cannot reproduce the observed real Redis version mismatch. These findings support adding a cross-service convergence regression, but do not approve an integration invocation or environment. `git diff --check` reported no tracked-file whitespace errors; the new report is untracked and this is not a test, lint/audit, or delivery approval.

## Shadow Plan — preflight-only

- Intent: correct resend synchronization while preserving fail-closed activation.
- Scope: read-only investigation and this review document until required governance/review exists.
- State-change category of proposed implementation: permission/security behavior and persistence/business-state mutation; live repair additionally has external effects.
- Exact verification command: none eligible; candidates above are pending profile review.
- Checkpoint: required; currently absent.
- Contract: current invitation endpoints, DTOs, identity outbox, coordinator, and version guard preserved; no claimed frozen-contract approval.
- Risk: a direct database or Redis shortcut could enable login against stale permissions. Incorrect transaction boundaries could send an unusable token, lose the audit, or replay a mutation.
- Sync-back: update existing feature artifacts and create a post-code review after implementation, then record any separate production repair evidence.

## Action Record — preflight-20261121

- Actor: Codex, current session.
- Approved scope and file boundary: user requested execution of the previously proposed fix with the repository workflow; this turn performed read-only preflight and created this review document only.
- Profile binding and exact commands: profile absent; no verification commands executed.
- State-change category: documentation only in this action; proposed security/business-state changes not executed.
- Human checkpoint: absent for implementation; not self-issued.
- Task execution grant: not issued; `/add-execute` preflight did not pass.
- Host execution-claim evidence: UNVERIFIED.
- Actions and result: confirmed absent governance/profile/task artifacts, inspected pending feature review and relevant code/tests, and persisted a concrete scope, regression matrix, and recovery requirements.
- Validation route: documentation structure and changed-path review only; no test/lint/build result claimed.
- Post-code review: N/A for this docs-only action; required after code delivery.
- Residual blocker: missing canonical governance, approved architecture/profile/commands, task record, and persisted material-state checkpoint.
- Sync-back decision: this evidence belongs to the existing invitation-lifecycle feature; do not mark its implementation complete or overwrite existing pending reviews.

## AI Agent Recommendation

- Status: PENDING HUMAN REVIEW
- Scope: resend/activation version synchronization correction and separate existing-account recovery.
- Recommendation: resolve the missing governance/profile evidence, review the scoped correction above, then prepare the existing feature's task/execution records and implement through `/add-execute`.
- Evidence: live read-only version comparison, exact failing readiness check and stack, matching source hashes, the unused coordinator injection, existing outbox/publication services, and missing execution artifacts.
- Risks and assumptions: the diagnosis is verified for the inspected account; other invitation/cancel defects are outside this correction. Runtime integration and the live repair entry point remain to be reviewed. No persistent SSH access remains.
- Alternatives considered: manual version edits, Redis deletion, or weakening the activation guard are rejected because they can invalidate authorization guarantees. Restart-only recovery is insufficient while global readiness passes.
- Required human decision: choose and persist canonical Project Ownership/Agent Execution, approve the relevant architecture bindings and exact verification commands, and record a material-state checkpoint for the scoped implementation. Review live repair separately before operational execution.

## Human Final Review

- Status: APPROVED
- Decision: `team;direct;ManhNT;approve implementation` — exact user response to the review-packet request for ownership, route, reviewer identity and implementation scope/candidate checks. This records the user's decision; it is not an Agent-issued approval. Approval is limited to the local implementation, existing proposed verification commands, and supporting workflow documentation. Production repair remains separately reviewable.
- Reviewer: ManhNT
- Reviewed at: 2026-11-21T19:16:19+07:00 (recorded in this session; no independently verified reviewer membership/identity claim).
- Follow-up: persist canonical governance/profile/task evidence, execute sequential local tasks, and produce a post-code review with verification limits. Do not deploy or alter production accounts under this approval.
