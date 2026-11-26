# TASKS — invitation resend version synchronization correction

- Scope: INV-RESEND-SYNC-1, corrective addendum only; other invitation/cancel/offboard work is excluded.
- Review: `../../../reviews/resend-invitation-version-sync-2026-11-21.md`.
- Governance: team / direct; reviewer supplied by user: ManhNT.
- Frozen contract: INV-RESEND-SYNC-1 in `.sdd/shared_context.md`.
- Profile: `.sdd/architecture-profile.md`; no package, schema, DTO, Auth-guard or frontend changes.

## Selected task snapshot

- [x] T001: Persist human review, governance/profile evidence, corrective requirements, and execution records.
  - Intent/DoD: current decision recorded verbatim, no inferred prior approvals, exact commands and boundary identified.
  - File boundary: `.sdd/shared_context.md`, `.sdd/architecture-profile.md`, `.sdd/constraints/{global,business,safety}.md`, existing invitation `CONTEXT.md`, `SPEC.md`, `PLAN.md`, this `TASKS.md`, and incident/post-code reviews in `.sdd/reviews/`.
  - Verification: document/reference consistency; no runtime command.
- [/] T002: Fix coordinated resend and add focused regression coverage; depends on T001. Implementation/approved unit checks PASS; awaiting required post-code Human review. Runtime convergence is not claimed.
  - Requirements: REQ-RS-001 through REQ-RS-005 in the corrective spec addendum.
  - Source boundary: `src/CleanArchCqrs.Application/Features/Invitations/Commands/ResendInvitation/ResendInvitationCommandHandler.cs`.
  - Test boundary: `tests/CleanArchCqrs.Tests/Invitations/InvitationLifecycleTests.cs`.
  - Exact checks: the API build and focused invitation test command listed in `.sdd/architecture-profile.md`.
  - Material checkpoint: ManhNT's local implementation approval in the incident review, recorded below. Preserve Auth readiness/version guards.
- [/] T003: Broader verification, recovery runbook, trace/sync and post-code review; depends on T002 implementation verification. Artifacts/checks prepared; awaiting Human delivery review.
  - Boundary: `docs/runbooks/resend-invitation-version-sync-recovery.md`, feature records, and `.sdd/reviews/post-code-resend-invitation-version-sync-2026-11-21.md`.
  - Exact check: full `CleanArchCqrs.Tests` command in the profile.
  - DoD: distinguish unit results from unexecuted cross-service/runtime verification and live repair; no production completion claim.

## AI Agent Recommendation

- Status: PENDING HUMAN REVIEW
- Scope: local correction, tests and recovery documentation described in the already-presented incident packet.
- Recommendation: execute these dependent tasks sequentially in the current session; retain separate production-repair review.
- Evidence: verified incident, source/projection contract, and existing test harness.
- Risks and assumptions: runtime integration was not included in the exact command candidates; record that limitation.
- Alternatives considered: direct SQL/Redis repairs and readiness bypass rejected.
- Required human decision: recorded local approval below; production repair and delivery review remain separate.

## Human Final Review

- Status: APPROVED
- Decision: `team;direct;ManhNT;approve implementation` — user's explicit reply to the scoped review-packet question. Applies to this local correction, documentation and proposed checks; not a production repair/deployment grant.
- Reviewer: ManhNT
- Reviewed at: 2026-11-21T19:16:19+07:00
- Follow-up: execute the selected local tasks, persist action/test evidence, and present the post-code review.

## Current Handoff State

- Selection: T001 → T002 → T003, sequential-handoff.
- Local implementation approved and performed; post-code delivery review PENDING. Live access key removed after investigation; no server access assumed.
- Runtime identity/enforcement: UNVERIFIED; no worker dispatch and no host-enforcement claims.

## Execution Record — E-invitation-resend-sync-local-A1

- Coordinator: Codex applying `/add-execute` in the current session.
- Project ownership: team; agent execution: direct; canonical governance resolution.
- Selection: ordered T001, T002, T003. Preflight blockers resolved for the scoped local correction by the recorded human decision; integration and production work excluded.
- Ownership/frozen contract: INV-RESEND-SYNC-1; ManhNT reviewer identity supplied by user. No overlap with another execution observed; no host atomic lock claimed.
- Profile/checkpoint: scoped Architecture Profile and Human Final Review above.
- Host execution-claim evidence: UNVERIFIED; direct execution, no worker.
- Attempt: 1; consecutive implementation failures: 0.
- Cooperative grant T001: `G-resend-sync-T001-A1`; route direct; task grant state RETIRED; consumption state CONSUMED; consumer `local-7f21c9ad-T001`; consumed before the documentation action; documentation outcome PASS.
- Cooperative grant T002 attempt 1: `G-resend-sync-T002-A1`; route direct; task grant state RETIRED; consumption state CONSUMED; consumer `local-9ac307bf-T002`; source API build passed, test compilation found two newly added using clauses at the file end (CS1529). Implementation defect only; scope/profile/checkpoint unchanged.
- Cooperative grant T002 attempt 2: `G-resend-sync-T002-A2`; route direct; task grant state RETIRED; consumption state CONSUMED; consumer `local-b1824a6d-T002`; fresh retry consumed before relocating imports and rerunning the same focused command; final local verification PASS. Consecutive implementation failures reset to 0 after successful verification.
- Cooperative grant T003: `G-resend-sync-T003-A1`; route direct; task grant state RETIRED; consumption state CONSUMED; consumer `local-4d60e1b8-T003`; consumed before broader verification/runbook actions; local checks/artifacts prepared, delivery review pending.
- Results/integration/sync-back: local approved checks PASS; post-code review prepared and PENDING HUMAN REVIEW. Selection state AWAITING_APPROVAL for delivery, not an implementation or runtime failure. Real MySQL/Redis integration and production repair/deployment unexecuted. Consumed grants cannot be reused for follow-up work.

## Shadow Plan — T001

- Intent/DoD: record the user's explicit scoped approval and correct the missing execution metadata without claiming historical or global approval.
- Boundary: T001 documentation paths above; state-change category: documentation of governance/security checkpoint, based on the explicit user reply.
- Verification: document and reference consistency only.
- Human checkpoint: ManhNT, 2026-11-21, exact reply above; no self-approval.
- Risk: scope creep or fabricated review; mitigated by preserving the quote and limiting applicability.
- Trace/sync: append corrective feature requirements and keep legacy invitation/cancel behavior unchanged.

## Action Record — T001

- Actor: Codex, direct current session; host identity/enforcement UNVERIFIED.
- Approved boundary: T001 documents; checkpoint: recorded ManhNT approval, exact quote in incident review.
- Grant/consumption: G-resend-sync-T001-A1, local-7f21c9ad-T001, consumed before action; terminal outcome documentation complete.
- Actions: recorded governance and scoped profile/constraints, preserved historical review scope, added corrective requirements and task/execution evidence.
- Verification: read/reference consistency; no test/build result claimed.
- State change: documentation of the human's governance/security decision; no runtime or account mutation.
- Post-code review: N/A for T001 docs; required after T002/T003.
- Residual blocker: none for scoped local source work; runtime integration and production repair remain separate.
- Sync-back: existing context/spec/plan now reference the corrective incident and task record.

## Shadow Plan — T002

- Intent/DoD: prevent resend from publishing an Auth identity version without coordinated DMS authorization publication; preserve fail-closed activation and existing guards.
- Scope: the resend handler and `InvitationLifecycleTests.cs` only, plus execution evidence. Contract INV-RESEND-SYNC-1 unchanged.
- Exact commands: API build and focused invitation tests from `.sdd/architecture-profile.md`.
- State-change category: security/permission behavior and business persistence; checkpoint ManhNT approval recorded before source edit.
- Grant/consumer: G-resend-sync-T002-A1 / local-9ac307bf-T002, RUNNING/CONSUMED; no host atomic claim inferred.
- Risk: a token sent before commit, stale-version retry, or missing publication. Mitigation: coordinator-owned mutation, no successful direct-save fallback, and regression tests.
- Trace/sync: REQ-RS-001..004; T003 records broader/runtime limits and recovery instructions.

## Action Record — T002 attempt 1 / retry eligibility

- Actor: Codex; direct; host claim UNVERIFIED.
- Approved boundary/checkpoint: unchanged T002 source/test files and ManhNT review.
- Commands: exact approved API build passed (0 errors, 13 warnings outside the changed handler); exact focused test command failed compilation with CS1529 at test lines 733/734.
- Diagnosis: implementation patch placed two import directives after the namespace contents. No specification ambiguity or scope expansion.
- Validation: no tests executed yet; no runtime or production change.
- Grant: A1 retired consumed; fresh A2 issued and consumed for the same boundary/commands/checkpoint. No grant reuse.
- Next action: relocate imports to the header and rerun the focused command; do not alter unrelated tests or packages.

## Action Record — T002 attempt 2

- Actor/route/claim: Codex / direct / UNVERIFIED.
- Grant/consumer: G-resend-sync-T002-A2 / local-b1824a6d-T002, consumed; local task outcome PASS.
- Changed boundary: resend handler and existing InvitationLifecycleTests file only.
- Requirement coverage: REQ-RS-001..004; coordinator scope/caller, commit-before-email ordering, two allowed version increments with matching identity events, pre-callback and pre-commit failure, existing receipt with no callback, absent coordinator, preserved email-failure persistence, and existing guard tests.
- Exact commands/results: approved API build passed, 0 errors/13 warnings in unrelated files; approved focused invitation command passed 23/23, no skips, after correcting the A1 import placement defect.
- State-change/checkpoint: local security/business-persistence code; ManhNT's recorded scoped approval.
- Validation limits: coordinator mocks and EF InMemory verify handler boundaries and persisted/event versions; real MySQL/Redis publication, actual concurrency and full invitation activation have not been exercised.
- Contract/sync: no DTO/schema/dependency/frontend/Auth-guard changes. Trace references corrective spec; T003 records broader regression and operational review.
- Residual blocker: runtime integration/deployment/production repair still require separate evidence/review; no live state changed.

## Shadow Plan — T003

- Intent/DoD: run the exact broad regression command, inspect the resulting source diff, document recovery and verification limits, and prepare the post-code review without self-approving delivery.
- Boundary: approved runbook and feature/review documents; no additional implementation files or runtime changes.
- Exact command: full CleanArchCqrs.Tests command from the scoped Architecture Profile.
- State-change category: local verification/documentation only; no production side effects.
- Checkpoint/contract: ManhNT local implementation approval / INV-RESEND-SYNC-1.
- Grant/consumer: G-resend-sync-T003-A1 / local-4d60e1b8-T003, consumed before action; host enforcement UNVERIFIED.
- Risks: unrelated pre-existing tests may fail; record and isolate instead of changing their implementation. Post-code review remains PENDING HUMAN REVIEW.

## Action Record — T003

- Actor/route/claim: Codex / direct / UNVERIFIED.
- Grant/consumer: G-resend-sync-T003-A1 / local-4d60e1b8-T003, consumed then retired; no reuse.
- Approved boundary/checkpoint: existing feature/execution documents, scoped runbook and post-code review; ManhNT local implementation approval.
- Exact command/result: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore` exited 0; 1039 passed, 7 existing skips, 0 failed, 1046 total.
- Actions/results: inspected implementation diff and whitespace, documented requirements/test evidence and retry, created `docs/runbooks/resend-invitation-version-sync-recovery.md`, and prepared `.sdd/reviews/post-code-resend-invitation-version-sync-2026-11-21.md`.
- Validation route: scoped source review and requirement trace/sync recorded; `git diff --check` clean. No formal independent audit/lint, runtime integration, Git READY, or human delivery approval claimed.
- State-change category: local tests/documentation; no production or account changes.
- Post-code review: PENDING HUMAN REVIEW at the referenced report. Tasks remain `[/]` until the required disposition is recorded; local implementation is not falsely reported as a live incident repair.
- Residual blockers: reviewed isolated runtime integration command/environment, Human delivery review, and separate production deployment/recovery approval/access.
- Sync-back: corrective CONTEXT/SPEC/PLAN, profile, constraints, incident review and this task record reference one another. No package/schema/shared DTO change.

## Completion/handoff — local delivery prepared

- Outcome: local implementation/build/regression PASS; Human decision required for delivery. Overall production incident remains open.
- Evidence: exact command results and the post-code review; no runtime convergence result inferred from coordinator mocks.
- Actor/next action: authorized Human reviewer reviews the post-code report, chooses any isolated integration follow-up and separately dispositions production deployment/account repair. No deploy command or repeated consumed grant is eligible under this record.
