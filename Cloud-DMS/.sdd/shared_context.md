# Project Ownership: team
# Agent Execution: direct

## Governance provenance

- Recorded at: 2026-11-21T19:16:19+07:00.
- Human reviewer: ManhNT, identity supplied by the user; team membership/host identity not independently verified.
- Exact human instruction: `team;direct;ManhNT;approve implementation`.
- Review target: `reviews/resend-invitation-version-sync-2026-11-21.md` and its proposed local implementation/test scope.
- Local implementation and verification are authorized. Production deployment, account repair, live invitation/password submission, Git commit/push, and new dependencies are excluded.
- Runtime identity/enforcement: UNVERIFIED. These records are cooperative workflow evidence, not host-enforced access control.

## Shared contract record — invitation resend correction

- Contract: INV-RESEND-SYNC-1; owner: ManhNT (reviewer supplied by user).
- Producer: DMS invitation resend handler and existing authorization coordinator/outbox.
- Consumers: Auth identity provisioning, Redis authorization projections, invitation activation.
- Compatibility: preserve endpoint, request/result DTOs, scope ownership, roles, token confidentiality, 120-second throttle, and fail-closed version checks. No schema changes.
- Implementation boundary and exact commands: `architecture-profile.md` and `features/user-lifecycle/invitation-lifecycle/TASKS.md`.
- Other feature ownership and legacy reviews are not retroactively approved by this record.
