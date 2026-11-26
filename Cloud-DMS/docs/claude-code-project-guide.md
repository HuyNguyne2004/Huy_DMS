# Cloud DMS: context guide for Claude Code

Updated: 2026-11-18. This is a navigation and onboarding guide, not a replacement for specifications or evidence from the current checkout. It grants no additional permission to change code, credentials, databases or cloud objects.

## 1. Establish the workspace before doing anything

This workspace has two independent Git repositories:

| Folder | Purpose |
| --- | --- |
| `Cloud-DMS` | Both .NET 8 services (Auth API and DMS API), the Kong gateway configuration, Python sidecars, database migrations, workers, backend tests and most business documentation. |
| `Cloud-DMS-FE` | React 19, TypeScript and Vite frontend, role portals and frontend contract tests. |

Paths below are relative to the backend root unless prefixed with `Cloud-DMS-FE/`, which means the sibling frontend repository. Locate the repositories rather than hardcoding a previous developer's Windows username.

Start with `git status --short` and `git branch --show-current` in each relevant repository. Preserve existing modifications. The latest migration feature may still be uncommitted; do not assume untracked files are disposable. Search for applicable nested `AGENTS.md` and `CLAUDE.md` instructions before editing a subtree.

Do not use `src_legacy_backup`, generated `dist`, `bin`, `obj` or `node_modules` as the implementation source. The frontend's nested `clouddms---sysadmin-portal` directory is not the active entry point; start from its root package.json and src/main.tsx.

## 2. Read these first, in order

1. `CLAUDE.md` and `AGENTS.md`: agent scope, architecture rules, review workflow, restricted actions and documentation requirements.
2. `CONSTITUTION.md`, `ARCHITECTURE.md` and `SECURITY.md`: project constraints, dependency boundaries and actual security behavior. Read these before proposing implementation changes.
3. `docs/00_TONG_QUAN_HE_THONG_VA_QUOTA.md`, then the relevant role guide: `docs/01_ROLE_SYSTEM_ADMIN.md`, `02_ROLE_TENANT_ADMIN.md`, `03_ROLE_DEPARTMENT_ADMIN.md` or `04_ROLE_EMPLOYEE.md`.
4. The task's feature `CONTEXT.md` and `SPEC.md`, followed by applicable implementation notes, `PLAN.md`, `TASKS.md` and execution reports. Use the map below rather than reading every feature folder.
5. The current controller, application handler/service, persistence mapping, provider implementation and relevant frontend caller. Trace an actual request before concluding how a workflow behaves.
6. Relevant tests and validation reports. Separate implemented behavior, automated evidence and unverified acceptance work.

The root frontend README is an old Create React App template. Current package.json, vite.config.ts and source are the reliable entry points for frontend commands and configuration. Some older plans also describe superseded designs. A plan or checked task is not proof of current behavior: record discrepancies between requirements, code and tests explicitly.

Documentation is distributed across `.sdd/features`, `.superpowers/sdd` and `docs/superpowers`. There is no `.sdd/architecture-profile.md` in this checkout; if another instruction references a missing file, report that gap instead of inventing its contents. Use `.sdd`, not the historical chat typo `.ssd`.

## 3. Understand the architecture

Cloud DMS is a multi-tenant document and storage-management system with SystemAdmin, TenantAdmin, DepartmentAdmin and User/Employee portals. Account roles, tenant membership, ownership, custody, sharing grants, quota and security state are separate concepts.

The backend repository holds **two .NET 8 services behind a Kong gateway**, and that split is deliberate and fixed:

- **Auth Service** (`src/CloudDms.Auth.*`) owns credentials, Google identities, sessions and tokens, with its own MySQL database. It issues RS256 access tokens valid for 5 minutes and rotates refresh tokens in an HttpOnly cookie, with a 7-day absolute session.
- **DMS API** (`src/CleanArchCqrs.*`) owns user profiles, organisation, permissions and all document business logic, with its own MySQL database and background workers.
- **Kong** (`Gateway/`, DB-less) validates the access token, routes `/api/auth` to Auth and the rest of `/api/` to DMS, and strips any identity headers the client sent. DMS trusts a request only when it arrives over mTLS with Kong's client certificate and the RS256 signature verifies against the configured public keys.

`UserId` is the only shared identifier. Neither service writes the other's tables; DMS creates a profile that cannot log in yet and provisions the identity in Auth through an outbox plus `IdentityProvisioningWorker`. Authorization decisions read a Redis snapshot and **fail closed** — never fall back to stale claims or a database query, and read a login 503 as "security state not ready", not "wrong password".

Each service keeps its own four layers, and the DMS API remains one deployed application with background workers. Do not add further microservices as a routine feature change.

| Layer | Start here | Responsibility |
| --- | --- | --- |
| API | `src/CleanArchCqrs.API/Program.cs`, `Controllers/`, `Middleware/` | Startup, request pipeline, authentication, policies and HTTP contracts. |
| Application | `src/CleanArchCqrs.Application/Features/`, `Common/Interfaces/`, `Users/` | Use cases, CQRS commands/queries, validators, orchestration and integration contracts. `Users/` now holds only the `GetMe` query; login moved to the Auth service. |
| Domain | `src/CleanArchCqrs.Domain/Entities/`, `Enums/` | Persistent business entities and states. |
| Infrastructure | `src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`, `Persistence/AppDbContext.cs`, `Persistence/Configurations/`, `Services/`, `Security/`, `Workers/`, `Migrations/` | EF Core/MySQL, Redis security, storage adapters, scanning/indexing and worker execution. |

Dependency direction: Application depends on Domain; Infrastructure depends on Application and Domain; API composes Application and Infrastructure. Provider-specific HTTP belongs in Infrastructure. Most controllers dispatch through MediatR, but some orchestration, including storage migration, uses an application service directly. Follow the actual entry point.

The Auth service mirrors this layout under `src/CloudDms.Auth.{API,Application,Domain,Infrastructure}`: `Controllers/AuthController.cs` and `GoogleAuthController.cs` for the public flows, `InternalIdentitiesController.cs`, `InternalSessionsController.cs` and `InternalSecurityRecoveryController.cs` for service-to-service calls authenticated by certificate, `Services/Rs256AccessTokenIssuer.cs` for token issuance and `Services/AuthSessionService.cs` for sessions.

MySQL holds logical metadata, quota and durable workflow state. Cloud providers hold physical objects. Redis holds security/session state and related caches; it is not the document database. Search/indexing has additional dependencies described in the search/read runbook. Docker runs Kong, both MySQL instances, Redis and the Python sidecars; `scripts/dev/start.ps1` then starts both APIs and the frontend, or opens Visual Studio with `-Debug`.

## 4. Choose the reading path for your task

### File/folder trees, sharing and View Shared

- `.sdd/features/user/share-file/SPEC.md` and `IMPLEMENTATION.md`.
- `docs/superpowers/specs/2026-10-28-multi-provider-folder-tree-design.md` and `docs/superpowers/plans/2026-10-28-multi-provider-folder-tree-backend.md`.
- `.superpowers/sdd/2026-10-28-multi-provider-folder-tree-backend/task-7-report.md` and `2026-10-31-sharing-upload-fixes.md`.
- Department-shared links: `docs/superpowers/specs/2026-11-01-share-to-department-shared-design.md` and its backend/frontend plans.
- Code: `Controllers/FilesController.cs`, `FoldersController.cs`, `DriveController.cs`; Application `Features/Files/Commands/ShareFile`, `Queries/GetSharedFiles`, `Features/Drive/Queries/GetSharedChildren`, `Features/Drive/Services`; Domain `ResourceGrant.cs`; Infrastructure `Security/FileAclQuery.cs`.
- Frontend: `src/features/user/views/SharedFilesView.tsx`, `components/ShareModal.tsx`, `SharedFolderBrowser.tsx`, and the API functions they call.

TenantAdmin accounts are excluded from sending/receiving ordinary shares, including mixed-role cases. Same-tenant eligible users can share across departments; department membership is not a universal same-department-only sharing rule. Department-shared links and offboarding custody have their own policies. Verify direct, inherited and group grants rather than testing only a legacy FileShare row.

### Create folder and multi-provider placement

- `.sdd/features/user/create-folder/SPEC.md`, `.sdd/features/files/create-folder/CONTEXT.md`, then the multi-provider documents above.
- Application `Features/Drive/Commands/CreateFolder/`, `Features/Drive/Services/ExternalFolderService.cs`, and `Features/Quota/Services/AccountFolderProvisioningService.cs`.
- Inspect quota allocations, external folder mappings, provisioning/retry status and provider capabilities. A logical database folder is not necessarily one universal provider folder.
- Frontend: `src/features/user/components/NewFolderModal.tsx` and the relevant portal's drive view/API caller.

### Uploads, transparent ZIP storage and downloads

- Read `docs/archive-transfers.md` and `.sdd/features/files/archive-transfers/SPEC.md` first; then `.sdd/features/files/upload/`, `download/` and `read-access/` documentation for the affected path.
- API `ArchiveTransfersController.cs`, `FilesController.cs` and `FileAccessController.cs`.
- Application `Features/Files/Archives/`, `Commands/UploadFile/`, multipart upload commands and `Queries/GetFileReadAccess/`.
- Infrastructure archive range extraction, storage adapters and document workers; inspect `FileEntry`, `FileContentVersion` and ArchiveMembers mappings.
- Frontend: `src/services/upload/storageZip.ts`, `CloudDirectUploader.ts`, `src/features/user/components/ArchiveBrowser.tsx`, and the upload caller in the active portal.

Transparent ZIP packaging is integrated into the existing upload flow; do not reintroduce a separate ZIP-upload button. Server transport compresses with Fastest; direct transport packages using Store mode. Legacy raw objects remain supported. Logical names/types and virtual members differ from physical ZIP keys/MIME/size. Members inherit package ACLs. Selected-member downloads use ranges and bounded decompression; do not download/extract the entire ZIP onto the server. Archive previews are out of scope, while the broader system still contains legacy/non-archive preview and search functionality.

### Offboarding and handover

- Start in `.sdd/features/user-lifecycle/`: `universal-user-offboarding/CONTEXT.md`, `core-data-handover-engine/`, and the appropriate `offboard-employee/`, `offboard-department-admin/` or `assign-vacant-department-lead/` documents.
- Read `offboard-employee/FOLDER-SHARING-INTEGRATION.md` for the implemented folder-sharing connection. It explains where older per-file-share plans were superseded.
- Application `Features/UserLifecycle/Commands/OffboardEmployee/`, `Features/TenantAdmin/Commands/OffboardDepartmentAdmin/`, `Common/Interfaces/IDataHandoverEngine.cs` and Drive handover services/messages.
- Infrastructure `Services/DataHandoverEngine.cs`; follow the actual frontend API caller by searching for the offboarding route/command.

Separate original authorship from current custody and folder access. New colleague/invitation handovers use a folder-level Viewer grant; recipients cannot write or reshare. Preserve outgoing shares and follow the engine's incoming-share revocation, invitation activation and outbox rules. Do not replace this with physical provider migration.

### SystemAdmin storage-provider migration

- `.sdd/features/system-admin/migrate-storage-provider/SPEC.md`, `PLAN.md`, `EXECUTION.md`, then `docs/storage-migration.md`.
- API `Controllers/Admin/StorageMigrationsController.cs` and `Middleware/StorageMigrationMaintenanceMiddleware.cs`.
- Application `Common/Interfaces/IStorageMigrationService.cs` and `Features/SystemAdmin/StorageMigrations/`.
- Domain `Entities/StorageMigration.cs`, provider migration counters/read-only state; Infrastructure `StorageMigrations/`, `Workers/StorageMigrationWorker.cs` and migration configurations.
- Frontend `src/features/system-admin/api/storageMigrations.ts`, `components/StorageMigrationPanel.tsx` and `views/StorageProvidersView.tsx`.

Currently GoogleDrive to GoogleDrive only. Copy exact physical bytes, verify, then atomically cut over each tenant's references and quota. Preserve logical IDs, shares, retained versions and ZIP manifests. Fence writers and respect reservations/source drain state. Cleanup is a separate explicit action after a 24-hour grace period; never delete source objects just because transfer finished. Persist/share Data Protection keys for resumable checkpoints. The interfaces leave room for future provider pairs; that is not a claim those pairs are implemented.

### Authentication, authorization, search and document readiness

- `SECURITY.md`, `sdd/spec/sso-auth-spec.md`, `.sdd/features/auth/`, `.sdd/features/files/read-access/`, `docs/search-read-runbook.md` and `docs/search-read-validation.md`.
- Login, refresh, logout and Google now live in the **Auth service**: `src/CloudDms.Auth.API/Controllers/AuthController.cs`, `GoogleAuthController.cs`, `Security/CsrfFilter.cs`, `Security/RefreshCookieWriter.cs`, and `src/CloudDms.Auth.Infrastructure/Services/Rs256AccessTokenIssuer.cs`. The older `RefreshController.cs`, `Users/Commands/Login/LoginCommandHandler.cs` and `Infrastructure/Services/JwtTokenService.cs` in the DMS API no longer exist — do not look for them.
- DMS API `Controllers/AuthController.cs` is only a public proxy for the seven auth endpoints Kong forwards without authentication; it grants nothing. Token verification lives in `Authentication/KongTokenAuthenticationHandler.cs`, `GatewayCertificateValidator.cs` and `Rs256KeyCache.cs`, with policy/middleware registration in Program.cs.
- Application authorization contracts and the file read-access query; Infrastructure `Security/` (snapshot store, ACL query, mutation coordinator) and document workers.
- Gateway routes, JWT plugin and identity-header stripping: `Gateway/README.md` and `Gateway/kong.yml.template`.
- Frontend `src/context/AuthContext.tsx`, `src/api/authClient.ts`, `src/api/axiosClient.ts`, `src/api/endpoints.ts`.

Security readiness fails closed. Login 503 can indicate unavailable Redis/security initialization; 500 needs the actual server-side exception. Do not disable security checks to make login work or assume every failure means a wrong password. Storage success does not mean a version is Clean/readable: scan status, coverage, current version and ACL still matter. Search/vector results never grant access by themselves.

### Quota and provider administration

- `docs/00_TONG_QUAN_HE_THONG_VA_QUOTA.md`, `docs/quota-feature/`, relevant role specifications and newer quota-routing/reduction designs in `docs/superpowers/specs/`.
- Application `Features/Quota/Allocation/`, upload `UploadQuota.cs`, SystemAdmin provider commands and quota workers.
- Distinguish granted quota, current used bytes, retained/staging physical bytes, external usage and migration reservations. Update/refund/rehome paths must preserve allocation-tree and provider accounting together.

## 5. Trace the frontend before changing a user flow

Read `Cloud-DMS-FE/src/main.tsx`, then `src/App.tsx`: authentication and role select SystemAdminPortal, TenantPortal, DepartmentAdminPortal or UserPortal. Next read the matching portal, view/component, API module and backend route. Shared display text does not prove two buttons use the same transport.

Inspect `src/api/axiosClient.ts`, `src/api/endpoints.ts` and `vite.config.ts` for URL/proxy/auth behavior. Do not print `.env` or secret-bearing configuration while debugging. Use safe examples and key names rather than dumping values.

## 6. Running and verifying changes

Use the current configuration and runbooks; do not overwrite appsettings or provider credentials with guessed values. MySQL, Redis and the dependencies needed by the selected workflow must be available. Database initialization is opt-in and may migrate/seed: inspect Program.cs before enabling it. Do not use ad-hoc DDL or mark migrations applied just to bypass an error.

Typical commands from the respective repository roots:

```powershell
# Backend: start the whole dev stack. Do not run the APIs individually.
.\scripts\dev\start.ps1
.\scripts\dev\stop.ps1
.\scripts\dev\Test-DevReady.ps1      # read-only diagnosis when login returns 503

dotnet build dotnet-clean-architecture-cqrs-starter.sln
dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj
dotnet test --filter "FullyQualifiedName~LayerDependencyTests"

# Frontend: npm.cmd avoids PowerShell blocking npm.ps1.
npm.cmd ci
npm.cmd run dev
npm.cmd run lint
npm.cmd run build
npm.cmd test
node tests/storage-compression.mjs
node tests/folder-creation-contracts.mjs
```

`dotnet run --project src/CleanArchCqrs.API` on its own no longer starts: the DMS API requires `UpstreamTls:CertificatePath` and throws at startup without it, and Kestrel demands Kong's client certificate in every environment. There is no `http` launch profile — `launchSettings.json` holds a single `Project` profile that sets no URL, and `start.ps1` assigns the ports. Reach the application through Kong at `https://localhost:8443`; the services themselves listen on 7443 (Auth) and 7444 (DMS), frontend dev on 3000, MySQL on 3307/3308, security Redis on 6380. Recheck `scripts/dev/start.ps1` and `package.json` rather than assuming these never change. `lint` currently runs TypeScript checking; production build alone is not a substitute.

Both databases need migrations applied manually, and the Auth API does not self-migrate the way the DMS API can. A missing Auth migration is the most common cause of a 503 on login in a fresh checkout. `scripts/dev/README.md` carries the exact commands, including the explicit connection strings both design-time factories require.

Backend test projects are `tests/CleanArchCqrs.Tests`, `CloudDms.UnitTests`, `CloudDms.SecurityTests`, `CloudDms.IntegrationTests` and `AuthService.UnitTests`. Read fixture setup before running integration tests; use disposable resources. Choose tests for the affected contract, including authorization denial and retry/cancellation/accounting cases where relevant.

`tests/CloudDms.UnitTests/Architecture/` holds guardrails that fail the build on violation: `LayerDependencyTests` for the Clean Architecture dependency direction, `EndpointAuthorizationCoverageTests` requiring every controller action to be authenticated or explicitly allowlisted (adding or removing an anonymous endpoint means updating both `AnonymousAllowlist` and `ExpectedAllowlistCount`), and `NoLegacyAuthTests`.

The RefreshTokenTests.cs compilation failure recorded on 2026-11-08 no longer applies: that file is not in the checkout. Storage migration's EXECUTION.md records a temporary harness exclusion, 791 passing backend tests (including 16 focused migration tests), three real MySQL integration tests and remaining live Google/browser acceptance. Treat those counts as historical evidence, not a permanent guarantee: rerun the relevant checks after new changes, and do not silently remove tests or claim the full suite passes.

## 7. Before reporting an investigation or implementation

State the user-visible workflow, entry point, business rules and affected data. Identify which documentation applies and any contradictions found. For a defect, distinguish its root cause from its HTTP symptom. For changes, explain scope and verification, preserve unrelated work and record limitations. Do not invent human approvals or treat a historical report as live test evidence.

A useful initial response to a new task is: "I located the relevant specification and traced the frontend action through the backend handler, persistence and storage/security dependencies. Here is the current behavior, the gap, and the affected components." Support it with actual file references rather than assuming previous chat history is available.

## Suggested first prompt for a fresh Claude Code session

> Read CLAUDE.md and docs/claude-code-project-guide.md in Cloud-DMS. Follow the applicable repository instructions. Inspect Git status in both Cloud-DMS and the sibling Cloud-DMS-FE without discarding work. Read the architecture/security documents and the specifications relevant to my task, then trace the current code. Summarize the workflow, files involved, discrepancies and test constraints before proposing changes. Do not alter databases, credentials or cloud data as part of onboarding. My task is: [describe the task].
