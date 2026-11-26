# Storage migration execution record

Date: 2026-11-08. Scope authorized by the user's instruction "execute the task" following PLAN.md. Implementation is delivered locally; no commit, deployment, user-database migration or live Google transfer was performed. Human final review remains pending.

## Delivered

- SystemAdmin migration API and Vietnamese management panel in the storage-provider screen: capability-based selection, draft, preflight, start, progress/history/items, pause/resume/retry/cancel, delayed cleanup and optional source retirement.
- Provider-neutral application coordinator and endpoint contracts; first implementation supports Google Drive to Google Drive using separate credentials and streamed resumable upload. Future providers implement endpoint capabilities without changing the logical migration workflow.
- Durable inventory, identity fingerprints, encrypted upload checkpoints, generated destination IDs, SHA-256 verification, byte-range checks for ZIPs, tenant cutover receipts, revision conflicts, retry limits and audited transitions.
- Atomic quota-tree merge and file/version/artifact remapping preserve sharing, logical IDs, scan/retention state and ZIP metadata. Existing destination allocation trees are merged. Historical physical space and promised quota are reserved separately.
- Cross-process InnoDB writer fence, participating-provider uniqueness, worker deferral and source read-only drain state. Credential renewal must retain account/root identity. Source data remains available until a separate cleanup action after 24 hours.
- Exact source-object deletion with destination revalidation and transactional retained-space release; empty-folder cleanup preserves provider roots and unrelated contents. Partial cancellation retains tenants already cut over.
- Four additive migrations, model snapshot and reviewable SQL in scripts/storage-migration-schema.sql. Schema was applied only to a disposable MySQL fixture.
- Fixed an existing unclosed JSX fragment in TenantStorageView.tsx that blocked frontend checking. No unrelated auth or offboarding tests were rewritten.

## Verification evidence

| Check | Result and scope |
| --- | --- |
| API/infrastructure compilation | Passed through EF scaffolding and integration/regression builds; baseline warnings remain. |
| Focused application and Google transport tests | 16 passed. Real ZIP bytes and range extractor; mocked Google HTTP, resumable offsets, strict range/identity checks, corruption, cancellation, quota merging, shares and retained versions. |
| MySQL integration tests | 3 passed against disposable MySQL 8.4 in Docker: concurrent shared/exclusive fences; affected/unrelated tenant maintenance; transactional cutover into an existing destination root and separate cleanup with real FKs/counters. Cloud endpoints mocked. |
| Broad backend regression | 791 passed, zero failed, including the 16 focused tests. Temporary harness compiles repository test sources except the pre-existing broken Auth/RefreshTokenTests.cs. This is not a claim that the standard test project compiles. |
| Frontend | npm.cmd run lint and npm.cmd run build passed. Existing large-bundle warning remains. Generated dist files were restored after verification. |
| Frontend contracts | node tests/storage-compression.mjs and node tests/folder-creation-contracts.mjs passed. |
| Existing offboarding contract script | Fails with ReferenceError: currentUser is not defined in its stale VM fixture. No offboarding source changed by this feature. |
| EF model | has-pending-model-changes reports no changes; SQL regenerated through AddMigrationSourceDrainState. |
| Whitespace | git diff --check passed in both repositories. |

Backend standard tests currently fail compilation because Auth/RefreshTokenTests.cs references undefined _userAuthRepoMock and _jwtTokenServiceMock. To avoid changing unrelated tests or project files, temporary harnesses outside the repository reference the real API/infrastructure projects and compile the existing test sources with matching package versions. Broad results are in %TEMP%/clouddms-migration-regression/migration-regression.trx. Focused harness: %TEMP%/clouddms-storage-migration-harness/MigrationTests.csproj. No repository csproj files were modified.

Reproducible repository integration command:

```powershell
dotnet test tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --filter FullyQualifiedName~StorageMigrationFenceIntegrationTests
```

The fixture owns and removes its test container. It does not use the application database. Docker Desktop was started for this verification and left running.

## Remaining acceptance and limitations

- Real Google OAuth, independent accounts, private-root ACLs, resumable interruption/abort and live cleanup must be exercised using disposable configured providers. Mocked HTTP tests do not replace this acceptance.
- Interactive browser tests of the new panel and actual shared-file/member downloads after a live move remain outstanding. Frontend evidence above is compilation and contract testing.
- Forced database/network process crashes, multi-replica takeover under load and pool-pressure testing remain outstanding. The implemented cooperative heartbeat and normal cross-process fence tests do not prove every crash scenario.
- Inventory and tenant-transaction bounds, null legacy allocation rejection, raw/ZIP byte preservation, safe empty-folder leftovers after cancellation and key-ring persistence requirements are documented in SPEC.md and docs/storage-migration.md.
- Start does not authorize automatic source deletion. Cleanup always requires a separate action and grace period. No production data was copied or deleted during development.

## Rollout handoff

Review the generated additive SQL and take the normal database backup before applying it. Deploy the same version to all writers/workers, preserve the shared Data Protection key ring, then follow docs/storage-migration.md with disposable Google providers. Complete live acceptance before a production move. Retain source credentials and source copies through verification; retiring the source is a separate final operation.
