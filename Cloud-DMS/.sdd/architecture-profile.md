# Architecture Profile — scoped invitation resend correction

Scope: local correction INV-RESEND-SYNC-1 only. This is not a blanket approval of unrelated feature bindings or operational commands.

## Repository evidence and approved bindings

- Runtime: .NET 8 target in the existing API/application/infrastructure/test project manifests. Installed SDK reported 10.0.401; using it does not change project target frameworks.
- Architecture: existing Clean Architecture, CQRS/MediatR and application ports; no new package or project reference.
- Persistence: existing EF Core/Pomelo MySQL, `AppDbContext`, authorization coordinator transaction, identity/authorization outbox. Existing scope publication owns Redis writes.
- Identity: separate Auth service and DMS; retain mTLS, version checks, and fail-closed activation. No readiness bypass.
- Test binding: existing xUnit/Moq/FluentAssertions/EF InMemory project `tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`.
- Runtime integration evidence: existing MySQL/Redis Docker fixtures and integration project. Running a new integration command/environment remains separately reviewable, as stated in the approved packet; no production test fixture is authorized.
- Constraints: `constraints/global.md`, `constraints/business.md`, `constraints/safety.md`, summarizing the existing locked Constitution and current security contracts.

## Approved verification commands

These exact candidates were presented in the review packet before ManhNT's implementation approval. They apply only to this local correction.

- Command: `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false`
  - Status: APPROVED
  - Evidence: existing API manifest and review packet; ManhNT decision below.
- Command: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore --filter FullyQualifiedName~InvitationLifecycleTests`
  - Status: APPROVED
  - Evidence: existing test manifest, `Invitations/InvitationLifecycleTests.cs`, and review packet.
- Command: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
  - Status: APPROVED
  - Evidence: existing test manifest and review packet.

No restore, package installation, production migration, publish, live repair, or integration invocation is implicitly added if one of these checks fails.

## AI Agent Recommendation

- Status: PENDING HUMAN REVIEW
- Scope: bindings/commands presented in the incident review packet.
- Recommendation: use existing services and tests for the local correction; retain separate review of runtime integration and production repair.
- Evidence: project manifests, coordinator/projection source, existing fixtures, and incident report.
- Risks and assumptions: mocks/InMemory cannot prove MySQL/Redis convergence; installed SDK differs from target framework.
- Alternatives considered: dependencies, direct Redis writes, security bypass and schema changes rejected.
- Required human decision: implementation scope reviewed by ManhNT; integration/deployment remain outside that decision.

## Human Final Review

- Status: APPROVED
- Decision: local implementation and the proposed verification scope, recorded from the user's review reply `team;direct;ManhNT;approve implementation` to the review-packet question. No historical approval is inferred.
- Reviewer: ManhNT
- Reviewed at: 2026-11-21T19:16:19+07:00
- Follow-up: execute the scoped local tasks; record results and any unavailable checks; production repair reviewed separately.
