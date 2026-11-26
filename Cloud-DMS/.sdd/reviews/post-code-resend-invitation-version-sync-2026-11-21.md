# Post-code review — invitation resend version synchronization

- Date: 2026-11-21 (Asia/Saigon).
- Contract: INV-RESEND-SYNC-1; scoped reviewer: ManhNT.
- Outcome: local implementation and approved verification PASS; delivery review PENDING HUMAN REVIEW. Production incident not yet repaired.
- Implementation authorization: exact user reply `team;direct;ManhNT;approve implementation`, persisted in the incident review and canonical governance/profile/task records. This post-code report is not approved by that prior implementation decision.

## Changed implementation boundary

- `src/CleanArchCqrs.Application/Features/Invitations/Commands/ResendInvitation/ResendInvitationCommandHandler.cs`
- `tests/CleanArchCqrs.Tests/Invitations/InvitationLifecycleTests.cs`

The resend version increment, invitation/identity-event enqueue and audit creation now occur in the existing coordinator's persistence callback. The handler does not independently save these changes. Tenant members use their tenant scope; accounts without a tenant use global scope. Missing coordinator/caller fails closed. A receipt that did not execute this callback cannot cause a token-less or replayed email. Email follows successful coordination; delivery failures retain committed state under the existing response contract and log only an exception type, not the recipient, token or SMTP details.

No database migration, package/project-reference, public endpoint/DTO, frontend, runtime configuration or Auth version/readiness check was changed.

## Exact verification evidence

Commands executed from the backend repository root, exactly as recorded in `.sdd/architecture-profile.md`:

| Command | Result |
| --- | --- |
| `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false` | Exit 0; 0 errors; 13 warnings in files outside the changed handler |
| `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore --filter FullyQualifiedName~InvitationLifecycleTests` | Final run exit 0; 23 passed, 0 failed, 0 skipped |
| `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore` | Exit 0; 1039 passed, 7 skipped, 0 failed; 1046 total |

The first focused invocation found a patch-placement error (two imports after the test class, CS1529). It executed no tests. The error was corrected within the same approved file boundary under a fresh retry grant and the identical focused command passed. This is recorded in `TASKS.md`; no dependency, command or scope change was used to obtain a pass.

Seven existing broader-suite skips concern download-ticket timing and offboarding/vacant-lead identity tests. They were not introduced, enabled or removed by this change and are not represented as passed.

## Requirements and trace

| Requirement | Evidence |
| --- | --- |
| REQ-RS-001 | Correct coordinator scope/caller and commit-before-email theory for tenant/global accounts; actual `InvitationIssuer`/`IdentitySync` enqueue matching versions |
| REQ-RS-002 | Failure before callback and failure before modeled commit; no independent database save/email; missing coordinator; existing receipt without callback |
| REQ-RS-003 | Repeated allowed resends coordinate versions 2 and 3 with matching identity outbox versions; Auth guard unchanged; real Redis convergence remains unverified |
| REQ-RS-004 | Email-failure persistence test and retained active/throttle/scope tests; recipient/exception detail removed from resend delivery warning |
| REQ-RS-005 | Recovery runbook separates fixed resend from preserved-invitation guarded recovery and explicitly forbids manual readiness/version rewrites |

Trace/sync: existing feature CONTEXT/SPEC/PLAN carry the corrective addendum; TASKS has consumed grants, Shadow Plans, Action Records and command results. The source method references the corrective spec. No other feature's ownership or legacy pending plan is declared approved.

## Static review and limits

- Clean Architecture preserved: existing application ports/coordinator; no new infrastructure dependency in the handler.
- Sensitive data: no incident credentials, emails, invitation/password values, raw outbox payloads or private keys included in artifacts. Test addresses/tokens are synthetic. Existing business audit contents are unchanged.
- `git diff --check` reports no tracked-file whitespace errors. No formal external lint/security audit tool was run or claimed; no new command was substituted for a missing profile binding.
- Existing DTOs, namespace/contracts, Auth security checks and migrations are unchanged.
- Source/test review performed in this direct session. No independent reviewer/worker execution is claimed; runtime identity/enforcement remains UNVERIFIED.
- Unit coverage uses a modeled coordinator and EF InMemory. It does not prove MySQL transaction rollback, real concurrency, asynchronous Redis publication, or final Auth activation/session issuance.
- Runtime integration command/environment was reserved for separate review in the approved packet and remains unexecuted. No tests used production services.
- Local production access key was previously removed. This task did not deploy, restart services, resend a live invitation or alter account/Redis state.

## Remaining operational work

1. Human review this change and its runtime evidence limits.
2. Review/execute a real MySQL/Redis convergence regression in isolated fixtures before claiming end-to-end acceptance.
3. Separately approve deployment and an existing-account recovery route from `docs/runbooks/resend-invitation-version-sync-recovery.md`.
4. Confirm the exact deployed account provisioning check returns `ready`, then let the invitee set their own password and verify assigned permissions.

## AI Agent Recommendation

- Status: PENDING HUMAN REVIEW
- Scope: local resend synchronization implementation, regression evidence and recovery runbook.
- Recommendation: review the local change; keep runtime integration and production deployment/repair pending rather than treating unit passes as live incident resolution.
- Evidence: exact approved build/test results, scoped diff, requirement mapping and execution records.
- Risks and assumptions: scope-based publication is asynchronous; activation may correctly remain temporarily unavailable until both outboxes publish. Existing stale projections need separate repair; restart alone is not sufficient. Concurrent requests were modeled at the receipt boundary, not exercised against a real database.
- Alternatives considered: direct Redis/SQL patches, reducing account versions, bypassing Auth checks and successful uncoordinated fallback rejected.
- Required human decision: accept/revise the post-code delivery and decide the isolated integration/deployment/recovery scope. Implementation approval is not reused as final delivery approval.

## Human Final Review

- Status: PENDING
- Decision:
- Reviewer:
- Reviewed at:
- Follow-up: review this delivery and its explicitly unexecuted runtime/production checks before deployment or declaring the live incident resolved.
