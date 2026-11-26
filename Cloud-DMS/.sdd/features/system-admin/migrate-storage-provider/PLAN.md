# Execution plan: SystemAdmin storage-provider migration

- Date: 2026-11-08 (Asia/Saigon)
- Status: IMPLEMENTED; automated MySQL verification passed; live-provider/browser and forced-crash acceptance pending (see EXECUTION.md).
- Requested outcome: SystemAdmin moves all Cloud-DMS-managed data from one connected Google Drive provider to another; preserve an architecture that can later support different provider types.
- Current authorization: user subsequently instructed “execute the task”, authorizing implementation of this plan. No live provider migration, database application or source deletion has been performed by the agent. Human Final Review below is not fabricated from execution authorization.
- Initial delivery: GoogleDrive -> GoogleDrive only, including separate accounts using separate credentials. This is a new background feature, not an extension of the offboarding data-handover engine.

## 1. Delivery decisions

1. Operate on two existing provider IDs, not account passwords entered into a migration form. Source and destination must differ and resolve to different supported storage locations. Reject aliases of the same account/root and overlapping source/destination roots in v1; do not infer identity from provider names.
2. Scope is the complete managed source provider, across all tenants. Include active and binned files, all retained physical content versions, referenced artifacts, empty logical folders, allocation trees and recoverable lifecycle state. Do not enumerate and import unrelated account files.
3. Preserve logical IDs, ownership/custody, department membership, resource grants, document versions, archive manifests, retention dates and malware scan states. Copy physical bytes exactly; do not unzip, recompress, export or create document versions.
4. V1 uses a disclosed maintenance window for affected writes. Reads and metadata browsing remain available. Pause affected uploads/replacements, moves/renames, sharing mutations, lifecycle/purge, quota mutations and offboarding operations that could change the migration inventory. Other unrelated providers/tenants may continue only when their operations do not touch locked resources or allocation chains.
5. Do not promise zero-downtime writes or automatically redirect uploads before quota/routing transfer is complete. The admin sees the affected tenants and estimated bytes before starting. Maintenance persists while paused; cancellation releases it only after in-flight work is reconciled.
6. Copy and verify first. Cut over one tenant's source-provider data and quota tree atomically. Within that tenant there is no half-updated file/quota state. Different tenants may finish at different times; overall progress reports this explicitly.
7. Keep source credentials valid and source reads enabled through verification and delayed cleanup. Do not implement migration by changing IsActive to false or overwriting source credentials with destination credentials.
8. Start authorizes transfer and database cutover only. Source deletion is a separate explicit SystemAdmin action after successful reconciliation and a read/download grace period. Retire the empty provider afterward; do not automatically delete its configuration/history.
9. A copied object does not become readable merely because its checksum matches. Preserve Pending/Failed/Infected security state; only already-authorized reads remain available. Resume deferred scans against the current location after cutover.
10. Destination capacity must accommodate both physical copies and the transferred quota commitments. An almost-empty source can still require substantial destination grant capacity. Do not shrink users' granted quota to make migration fit.

## 2. Existing implementation evidence and integration risks

| Existing component | Consequence for this feature |
| --- | --- |
| Domain/Entities/FileEntry.cs and FileContentVersion.cs | Both the current pointer and every retained version have provider references. Updating FileEntry alone is insufficient. |
| Domain/Entities/ArchiveMember.cs | Paths are keyed to tenant/package/version; keep IDs and rows unchanged when ZIP bytes are identical. |
| Domain/Entities/ExternalFolder.cs; Application/Features/Drive/Services/ExternalFolderService.cs | Physical IDs are provider-specific. Recreate/reuse mappings by logical node identity, including empty folders; never match ownership by display name alone. |
| Infrastructure/Persistence/Configurations/QuotaAllocationConfiguration.cs | Unique (OwnerKind, OwnerId, StorageProviderId) means destination allocations can collide. Merge mapped allocation trees, never blindly change every provider ID. |
| Application/Features/Quota/Allocation/ProviderCapacity.cs; Infrastructure/Workers/StorageCapacitySyncWorker.cs | Grant capacity and physical usage are different. Copy reservations and staging must remain visible to placement, grant allocation and periodic capacity reconciliation. |
| Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs | Active direct sessions reserve quota, can finish later, and retain previous versions. Drain/reconcile sessions before taking a stable inventory. |
| Infrastructure/Workers/* and Infrastructure/Search/DocumentIndexProcessor.cs | Scan, preview, reconciliation, grant expiry, retention and purge workers can race cutover. Every affected writer needs a migration guard and stale-worker fencing. |
| Application/Features/SystemAdmin/Commands/DeleteStorageProvider/DeleteStorageProviderCommand.cs | Current handler removes the provider row without a migration-aware preflight. Add explicit guards and actionable errors rather than relying on FK exceptions. |
| Application/Features/SystemAdmin/Commands/UpdateStorageProvider/UpdateStorageProviderCommand.cs | Current handler resets IsActive/Status on credential update. Migration state must be separate and cannot be cleared by this update path or capacity alerts. |
| Infrastructure/Services/Storage/GoogleDriveStorageService.cs | Existing download is streaming and range reads exist. Add migration inspection, identity, durable transfer checkpoints and exact-copy verification without coupling the coordinator to Google SDK types. |
| API/Controllers/Admin/StorageProvidersController.cs | Existing admin surface uses system.manage. Add equivalent server-side SystemAdmin enforcement to migration commands, queries and worker initiation. |
| Frontend src/features/system-admin/views/StorageProvidersView.tsx | Add migration entry, preflight review, progress and cleanup controls here; use existing queries/commands/type modules. |

Paths in this table are relative to backend src/CleanArchCqrs unless explicitly marked Frontend. Recheck current code before implementation: older provider specs still mention the removed single-provider tenant column and must not drive schema decisions.

## 3. Architecture with room for other storage types

Keep the orchestration provider-neutral:

- Domain: durable job/item/tenant-cutover/reservation states; no Google SDK types.
- Application: commands, queries, migration coordinator, maintenance guard, inventory planner, quota mapping, verification and cleanup policies.
- Infrastructure: persistent leased worker, Google Drive migration endpoints and optional provider-native copy strategy, EF configurations and migration.
- API: admin-only routes returning job IDs/progress, not synchronous HTTP transfers.
- Frontend: provider selection, validated estimate, maintenance notice, job progress and controlled cleanup.

Proposed interfaces in Application/Common/Interfaces (names may be refined before coding):

| Interface | Responsibility |
| --- | --- |
| IStorageMigrationEndpointFactory | Resolve migration capabilities and clients for a provider. Existing adapters need not all gain Google-only methods. |
| IStorageMigrationEndpoint | Resolve account/root identity; inspect object identity/size/MIME/checksums; open bounded source reads; manage destination resumable upload checkpoints; find job-owned objects; verify/delete exact objects. Capabilities explicitly declare support. |
| IStorageTransferStrategy | Select compatible source/destination transport from a capability registry. Return a durable destination receipt. |
| IStorageMigrationGuard | Enforce persistent provider/allocation/resource maintenance and a fencing epoch in every participating command/worker transaction. |
| IStorageMigrationCoordinator | Inventory, reserve, copy, verify, tenant cutover, reconciliation and cleanup using the existing mutation/coordinator rules where applicable. |

First strategy: streamed Google -> Google transfer using each endpoint's own credentials. This works without requiring the two accounts to share objects with each other. Add a conditional native-copy optimization only when the destination identity demonstrably has access, copying is permitted, and destination placement/security can be verified; it is not a prerequisite for v1 acceptance.

Future Google -> OneDrive/S3 adds endpoint/transport implementations and capability tests. It must not change job tables, progress API, quota mapping or UI workflow. Unsupported pairs return a structured preflight error. Do not implement OneDrive/S3 transfers in this delivery.

Google-native document export, ownership transfer, shortcuts and account-wide ACL migration are out of scope. If a managed reference unexpectedly resolves to one of these, preflight blocks it explicitly; it must not silently convert content.

## 4. Persistent data and states

Create additive schema, subject to current-model review; generate SQL for review and do not run it as part of writing this plan.

- StorageMigrationJob: IDs/types, creator/time, provider config/identity fingerprints, scope, preflight revision, state, counters, failure summary, maintenance epoch, lease owner/expiry, concurrency version and cleanup-not-before time.
- StorageMigrationTenant: TenantId, state, snapshot/inventory revision, allocation-map revision, verified totals, cutover receipt/epoch and timestamps. One durable commit marker makes a lost commit acknowledgement recoverable.
- StorageMigrationItem: tenant, resource/version/artifact identity, source provider/key/fingerprint, expected size/hash/scan status, destination key, strategy, encrypted checkpoint/session reference, confirmed offset, verification result, attempts, retry-after, error code, lease/fencing version and cleanup state.
- StorageMigrationAllocationMap: source/destination allocation IDs, expected versions, parent/root mapping and transfer amounts. Use a job-specific map so existing destination allocations can be reused safely.
- StorageMigrationReservation: remaining physical bytes and grant commitments; consumed/released transactionally. Integrate with existing provider/allocation locks and capacity formulas rather than create an independent unchecked counter.
- Provider migration controls: a distinct maintenance/placement state and epoch; stable account/root fingerprint. A status label in the UI alone is not enforcement.
- Add a physical-location revision/fencing token to content locations if current guards cannot fence relocation without changing DocumentVersion. Include every affected scan/publication/delete/read cache check. DocumentVersion remains a content identity.
- Use a distinct-object manifest plus reference mapping when several rows reference the same source object. Copy/account once; update all references; delete only when no live reference remains. Reuse the item/reference manifest for deterministic folder provisioning receipts.

Uniqueness: one active migration participation per provider (including cleanup until locks/reservations can safely be released); one item per physical source object within the job; one reference per represented row; one cutover receipt per job/tenant; one destination provisioning mapping per logical node.

Job states: Draft -> Validating -> Ready -> Draining -> Copying -> Verifying -> Cutover -> Migrated -> CleanupPending -> Completed. Add Pausing/Paused, WaitingForRetry, Blocked, Cancelling/Cancelled and Failed with explicit permitted transitions. Migrated means application data is served from destination; Completed means approved cleanup is reconciled. Progress counters derive from durable item states, not ephemeral logs.

## 5. End-to-end workflow

### 5.1 Preflight and review

1. SystemAdmin selects source and destination Google Drive provider IDs.
2. Resolve actual account/root identities, credential access, root overlap and supported binary content. Verify source readable and destination writable/private using a tracked temporary probe, then clean up the probe idempotently.
3. Inventory managed objects from SQL, with explicit tenant scoping despite SystemAdmin's cross-tenant authority. Include all retained/binned versions, artifacts, stale legacy references and empty logical folders. Never infer the inventory solely by listing a cloud root.
4. Check cloud existence/size/fingerprint and database quota consistency. Missing source objects, contradictory location pointers, unresolved upload intents, unknown usage or unmappable allocation chains block Ready; do not silently skip them. Include zero-byte and allocation-only tenants.
5. Report active sessions/workers to drain; physical bytes to copy, total granted quota to transfer, destination existing allocations, temporary duplicate footprint, affected tenants and known blockers. Estimates expire; start revalidates and uses a revision/ETag to reject stale confirmation.
6. Native-copy eligibility is optional and per object. Record the selected transport; do not assume matching provider types guarantees server-side copy.

### 5.2 Start, drain and take a stable snapshot

1. Idempotent start atomically claims both provider migration locks, reserves required destination headroom and enters maintenance. Lock ordering is deterministic to prevent A->B/B->A deadlocks.
2. Reject new source placement/allocation and writes to affected resource/allocation chains with a structured conflict response. For v1, lock the affected tenant's quota mutations on source/destination so target-chain merging remains stable.
3. Let existing sessions finish before a defined drain deadline, or reconcile/abort them with exact quota refunds. Do not migrate live multipart objects or leave reservations on source. Existing retries/recovery workers must honor the guard.
4. Wait for in-flight mutating commands and leased worker publications to exit or lose fencing authority. Newly queued events remain durable and defer instead of exhausting retry budgets.
5. Rebuild/finalize the inventory and reservation amounts under maintenance. A new/unresolved reference prevents snapshot completion. Never hold a DB transaction open during Google requests.

### 5.3 Prepare folders and copy

1. Provision tenant/department/user/shared/logical folder hierarchy at destination by stable logical IDs, including empty folders. Reuse valid existing destination mappings and enforce private managed placement. Track newly created folders with durable recovery receipts; do not delete pre-existing destination folders on cancellation.
2. Start with bounded concurrency (configurable, initially two objects); use bounded chunk buffers, ResponseHeadersRead, cancellation, request deadlines and Retry-After/exponential jitter for transient/rate-limit failures. Never buffer a whole archive in RAM or extract it on disk.
3. Persist a job/item identity before remote writes. Tag destination creations with recoverable app metadata where supported. After a timeout/unknown acknowledgement, discover/reconcile that identity before creating another object. Multiple candidates block reconciliation or are verified/cleaned deterministically; do not promise exactly-once cloud creation.
4. Persist resumable upload checkpoints securely. On restart, query the remote confirmed offset; resume source range reads with identity validation. If a session expires, reconcile any completed object before restarting the item's transfer. Never advance logical progress based only on attempted bytes.
5. Keep ZIP and legacy raw bytes identical, with physical MIME preserved. Existing 100 MiB upload UI limits do not define aggregate migration size; no new limit should accidentally reject older stored content. Stream historical objects using configurable migration limits.

### 5.4 Verify

1. Verify destination object identity, correct account/root, private placement, size and SHA-256 against an established source checksum. Existing database SHA-256 is useful only when it matches current source identity. A missing hash requires a bounded source hash pass or hashing during the full transfer.
2. Use provider SHA-256 when available and validated. Otherwise read destination through a bounded hashing stream. MD5/ETag alone is not the cryptographic success criterion. For resumed transfers, do not mistake a hash of only the resumed tail for the whole-object hash.
3. Recheck the source fingerprint around the transfer. External mutation fails that item. Existing external source copies/ACLs are not revoked by application-level migration.
4. For ZIP objects perform a small selective range compatibility check using the existing reader (and a manifest member when present). Empty-folder ZIPs verify directory metadata without inventing a file member.
5. Any verification failure leaves source authoritative and destination staging non-authoritative. Preserve security state: checksum verification never changes Pending/Failed/Infected to Clean.

### 5.5 Tenant cutover and quota mapping

Only start once every required physical object and folder mapping for the tenant is verified.

1. Build destination allocation map top-down. If owner has no destination allocation, create one with mapped parent/root. If one exists, validate compatible lineage and merge transferred granted/allocated/used quantities; recompute/check child totals. Preserve total granted capacity per owner across providers and prevent duplicate logical usage.
2. Lock provider counters, source/destination allocation rows and tenant migration record in a deterministic order; verify snapshot, source location and allocation versions plus maintenance epoch.
3. In one short SQL transaction, update all relevant FileContentVersion locations, current FileEntry pointers/QuotaAllocationId, artifact locations and destination ExternalFolder mappings; apply quota mapping; retire emptied source allocations in dependency order only after all references are moved. Retain historical mapping in migration records for audit/recovery.
4. Preserve resource IDs, parent IDs, ArchiveMembers, grants, custody, retention, scan status and document versions. Advance location/concurrency revisions and invalidate affected location/read caches through the existing coordinator/outbox mechanism. Revalidate reads/worker publications against location revision so stale work cannot publish against the old provider.
5. Consume the corresponding destination reservations atomically. Logical usage transfers once. Destination physical copies become authoritative; source copies remain explicitly accounted as retained migration staging until actually removed. Distinguish retained historical-version staging from temporary migration duplicates.
6. Save the tenant cutover receipt in the same transaction. A crash afterward reads this receipt and continues; it must not replay quota additions. No Google API calls run inside the transaction.
7. Release that tenant's write maintenance only after all normal writers can resolve the destination allocation/mapping and the source cannot receive new placement. Resume deferred scans/lifecycle work against current locations.

Large tenants need set-based updates from the durable reference map, measured lock duration and preflight transaction-size limits. Do not silently split a tenant cutover into partially committed chunks. If practical limits are exceeded, block it and design location indirection or a separately reviewed smaller cutover unit before delivery.

### 5.6 Reconciliation and source cleanup

1. Re-query all reference tables, allocations, active/recovering sessions, intents, deferred workers and external folder mappings. No managed source reference may be omitted because a query filter hid deleted/binned rows.
2. Expose Migrated only when every tenant is cut over and the remaining source footprint is known retained cleanup data. Keep the source in a readable, non-placement state.
3. After the configured grace period covering maximum issued URL TTL, known in-flight response handling and a rollback window, SystemAdmin reviews the report and requests source cleanup. Enforce this boundary on the API, not just a button. With no bounded stream duration, report the limitation; a time delay alone cannot prove all old readers ended.
4. Before each delete, check the exact source key/fingerprint, no live SQL reference and a valid verified destination. Delete only inventory-owned managed objects, never recursively delete the provider root. Retry uncertain deletes; 404 is successful only after identity/no-reference reconciliation.
5. Clean tracked migration-owned folders bottom-up only when confirmed empty. Existing/unrelated cloud content prevents automatic folder deletion. Direct shared-drive consumers and downloaded copies cannot be revoked by this cleanup.
6. Release retained physical accounting only after confirmed deletion; reconcile capacity sync so our staging copies are not double-counted as external usage. Remove obsolete source mappings when safe and retain job audit history.
7. Mark Completed only when known cleanup objects and reservations are reconciled. An unrelated cloud object does not become a migration target or justify claiming the whole Google account is empty. Offer source retirement as a separate guarded action.

## 6. Failure, pause and cancellation contract

| Situation | Required behavior |
| --- | --- |
| Process crash / two workers claim same item | Persisted lease + fencing epoch; stale worker cannot advance progress/cutover/delete. Reconcile a completed remote operation before retry. |
| 429/transient network error | Bounded retry with jitter and provider retry hints; show retry state; keep source authoritative before cutover. |
| Revoked credentials / destination full | Block/pause with actionable error; preserve checkpoint/reservations, do not spin indefinitely or delete source. Re-test rotated credentials against the same account identity. |
| Config/account/root edit or provider deletion | Reject while participating in a job. Allow audited token refresh only if account/root identity is unchanged; changing accounts needs cancellation/replanning. |
| User/worker modifies locked data | Reject/defer via shared guard. Fence transactions begun before maintenance. Unexpected external object mutation blocks affected item. |
| Pause | Stop scheduling and checkpoint active work; maintenance/reservations remain explicit. Resume revalidates identity, capacity and leases. |
| Cancel before any tenant cutover | Fence workers, reconcile cloud outcomes, clean only job-created unreferenced destination objects, release locks/reservations; report cleanup pending until reconciled. |
| Cancel after some tenant cutovers | Already moved tenants stay at destination; remaining tenants stay at source. Reconcile state and release unconsumed reservations safely. Do not automatically switch references back or mark the provider fully migrated. |
| Cutover committed but acknowledgement lost | Read durable tenant receipt and location revisions; never duplicate quota transfer. |
| Source deletion fails | Continue serving destination; keep CleanupPending and retained-space accounting. Retry exact cleanup item. |

Rollback after cutover is a separately validated reverse migration, not simply restoring old provider IDs; writes may already have resumed on destination. Deferred cleanup provides recovery copies, not an automatic lossless rollback guarantee.

## 7. Proposed SystemAdmin API and UI

Base route: /api/admin/storage-migrations. Apply existing system.manage policy and verify SystemAdmin-only semantics server-side. SystemAdmin's cross-tenant orchestration authority must not grant file-content browsing to other roles or to the admin UI.

| Endpoint | Behavior |
| --- | --- |
| POST / | Create draft with sourceProviderId/destinationProviderId; idempotency key. Reject unsupported pairs. |
| POST /{id}/validate | Enqueue preflight; explicit probes are tracked and cleaned. |
| GET /{id} | Snapshot, blockers, maintenance scope, capacity estimate, progress and action availability. |
| GET /{id}/items | Paginated item/tenant failure summaries; no credentials or signed upload URLs. |
| GET / | Paginated migration history. |
| POST /{id}/start | Check preflight revision, idempotency key and admin acknowledgement of affected maintenance; return 202. |
| POST /{id}/pause, /resume, /retry-failed, /cancel | Idempotent state transitions with concurrency preconditions. Retry does not skip verification. |
| POST /{id}/cleanup | Explicit destructive cleanup request after Migrated and grace/reconciliation checks; return 202. |

Use structured errors: MIGRATION_IN_PROGRESS, MIGRATION_MAINTENANCE, PREFLIGHT_STALE, SAME_STORAGE_LOCATION, UNSUPPORTED_MIGRATION_PAIR, INSUFFICIENT_PHYSICAL_CAPACITY, INSUFFICIENT_GRANT_CAPACITY, SOURCE_REFERENCE_INVALID, SOURCE_CHANGED, CREDENTIAL_IDENTITY_CHANGED and CLEANUP_NOT_READY. Existing HTTP error conventions decide exact envelope; distinguish forbidden (403), state conflict (409), validation and unavailable dependencies.

Frontend: StorageProvidersView offers 'Move data' for eligible providers. A modal selects destination, runs validation and shows source/destination identities, tenant count, object count, stored bytes, quota commitments, maintenance impact and cleanup policy. A progress page shows phase, confirmed bytes, objects/tenants completed, retryable blockers and persistent pause/cancel state. Poll existing HTTP query layer initially; no new realtime dependency is needed. Add a separate cleanup confirmation naming the source provider and managed-object scope. Hide unsupported targets for now and explain future availability without pretending a transfer is supported.

## 8. Ordered implementation work packages

| Order | Work package and file boundary | Completion evidence |
| --- | --- | --- |
| M0 | Derive SPEC.md, task acceptance matrix and maintenance/cleanup settings from this plan under .sdd/features/system-admin/migrate-storage-provider/. Recheck architecture/security/current test baseline and Google credential scenarios. | Reviewed scope explicitly includes whole-provider/all-tenant migration, write maintenance and separate cleanup. |
| M1 | Domain/Entities + Domain/Enums; Application/Common/Interfaces; Infrastructure/Persistence/Configurations, AppDbContext/IApplicationDbContext and a scoped additive migration. | State-machine and schema/unique-index tests; generated SQL reviewed; no unrelated snapshot drift. |
| M2 | Application migration guard; source/destination placement and quota services; upload/replacement, folder/file/share mutation and user-lifecycle paths; existing relevant workers and provider update/delete handlers. | Concurrency tests prove stale writers cannot commit and source reads still work; capacity sync cannot erase migration state/accounting. |
| M3 | Application/Features/SystemAdmin/StorageMigrations preflight/inventory/reservation handlers and models. | Hidden/binned/retained versions, artifacts, empty folders, allocation collisions, alias roots, credentials and insufficient-capacity scenarios covered. |
| M4 | Infrastructure/Services/Storage/Migration Google endpoint + streamed transfer strategy, durable upload checkpoints, recoverable object discovery and checksum/range verification. Existing GoogleDriveStorageService only gains reusable streaming primitives when needed. | Independent-account transfer passes without cross-account sharing; crash/retry/expiry tests preserve exact ZIP/raw bytes and bound memory. |
| M5 | Application coordinator and Infrastructure/Workers/StorageMigrationWorker; per-tenant atomic cutover, quota map, leases/outbox receipts and stale-location fencing. | Real-MySQL concurrent/crash tests prove all-or-nothing tenant mapping, no quota duplication and safe worker restart. |
| M6 | Reconciliation, explicit delayed source cleanup and cancellation paths; capacity-sync/purge integration. | No deletion before verification/authorization; failures preserve reads; only exact managed source objects are removed; reservations release once. |
| M7 | API/Controllers/Admin/StorageMigrationsController plus DI/worker registration and admin audit events. | SystemAdmin allowed; tenant/department/employee rejected; all command transitions/idempotency validated; long work returns 202. |
| M8 | Frontend src/features/system-admin/views/StorageProvidersView.tsx, new migration modal/progress components, api/systemAdminCommands.ts, api/systemAdminQueries.ts and types. | Admin can validate/start/observe/pause/resume/retry/cancel/cleanup; unsupported types and write maintenance clearly represented. |
| M9 | Regression, isolated cloud acceptance, SDD/operational guide and rollout rehearsal. | Evidence matrix below complete; additive DB rollout reviewed; cleanup starts disabled pending actual migration acceptance. |

Dependencies: M0 -> M1 -> M2 -> M3 -> M4 -> M5 -> M6 -> M7 -> M8 -> M9. Keep source-code changes scoped to this feature and necessary integration guards; preserve unrelated dirty workspace changes. No new NuGet/npm package is expected; verify SDK capabilities before proposing one.

## 9. Verification and acceptance matrix

1. Authorization/API: SystemAdmin-only actions/history, explicit tenant-scoped inventory, no content/credential leakage, duplicate starts, stale revision, concurrent A->B/B->A and shared-target conflict.
2. Byte integrity: raw legacy files, Store/Fastest ZIPs, nested/Unicode/empty folders, zero-byte files, range downloads before/after, missing hashes, resumed-tail hashing, checksum mismatch and out-of-band source mutation.
3. Data continuity: personal/shared departments, explicit/inherited file/folder shares, TenantAdmin content/sharing restrictions, offboarding custody, binned restore, retention dates and legacy download behavior remain correct.
4. Complete inventory: retained versions, duplicate physical references, artifacts, allocation-only tenants, invisible/deleted rows, pending/failed/infected scan versions, orphan/contradictory references and cloud-native-document rejection.
5. Quota: destination has no allocation; destination already has same owner/root/children; source grant exceeds bytes; destination enough bytes but insufficient commitments; retained-version and duplicate staging counted once; cancel/retry/cutover/lost-ack/recovery never double reserve/refund.
6. Concurrency: upload already started, direct completion race, purge/retention/grant expiry, folder move/share change, offboarding, worker stale scan publish, capacity sync, provider credential edit and competing migration.
7. Recovery: kill worker after remote create, after confirmed chunk, after verification, during tenant transaction, after commit/before acknowledgement and after delete/before counter update. Resume must converge from durable records.
8. UI: status survives reload; confirmations describe actual maintenance/source cleanup scope; errors are actionable; partial tenant completion is honest; unsupported storage type cannot be submitted.
9. Real Google acceptance: two isolated test accounts/providers and representative managed data; source and destination credentials tested independently; no accidental inherited public permission; expected destination placement and SHA-256; explicit cleanup removes only disposable fixture objects. Native-copy optimization gets separate positive/denied-capability coverage if included.
10. Performance: bounded memory independent of aggregate size, rate-limited workers, measured DB cutover locks, paginated inventory/progress and no network calls within SQL transactions. Job-completed and cleanup-completed totals reconcile with SQL and provider observations.

Planned commands (run only during implementation, from respective repository roots; use unique output directories if the user's API is running):

```powershell
# Backend: focused suite plus existing regressions
dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter FullyQualifiedName~StorageMigration
dotnet test tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter FullyQualifiedName~StorageMigration
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
# Frontend
npm.cmd run lint
npm.cmd run build
node tests/storage-compression.mjs
node tests/folder-creation-contracts.mjs
node tests/offboarding-contracts.mjs
```

Real-MySQL/Redis integration tests require their isolated fixture environment; real Google tests require explicit disposable-account configuration and cleanup scope. Do not run a production transfer while testing. Prior chat evidence reported existing frontend JSX and backend test failures; establish a fresh baseline and distinguish them from migration regressions rather than assuming they still exist.

## 10. Rollout and operational boundaries

Deliver schema and disabled migration worker/actions first; validate read compatibility. Enable for isolated Google fixtures, then a small managed source, with metrics for verified bytes, retry queue, lock duration, reservations and cleanup backlog. Validate job reconciliation before offering cleanup. Take a database backup and retain source credentials/objects during cutover acceptance. Never execute source deletion as an incidental test/build/startup step.

Initial limitations: maintenance for affected writes, binary Cloud-DMS-managed content only, one active participation per provider, whole-provider scope, Google->Google first, no automatic reverse cutover after writes resume. The provider-neutral contracts deliberately leave room for other type pairs and a later online delta-copy mode, without requiring those features now.

## 11. External API evidence

Google publishes separate binary download/Range and resumable upload workflows. Capability/metadata checks are needed rather than assuming all Google accounts have equivalent copy/access behavior. These references inform the proposed adapter; they do not prove the user's credentials/configuration are ready.

- [Download and export files](https://developers.google.com/workspace/drive/api/guides/manage-downloads): binary reads and range semantics.
- [Upload file data](https://developers.google.com/workspace/drive/api/guides/manage-uploads): resumable sessions, status/recovery and chunk rules; implement those rules rather than inventing a multipart protocol.
- [Files resource](https://developers.google.com/workspace/drive/api/reference/rest/v3/files): capability, identity and checksum metadata; checksum fields may be absent.
- [files.copy](https://developers.google.com/workspace/drive/api/reference/rest/v3/files/copy): optional same-provider copy API, not a universal cross-account move guarantee.

## 12. Shadow plan / action record

- User request: write an execution plan for a SystemAdmin GoogleDrive->GoogleDrive move, retaining future cross-provider extension points.
- Actions completed on 2026-11-08: read existing provider/controller/storage/quota/worker/folder configuration sources, inspect frontend integration points and verify relevant Google API documentation; write this plan.
- File boundary for this planning turn: this PLAN.md only. No source, settings, credentials, database, connected provider or cloud object changed; no test execution or deployment performed for this plan.
- Next execution boundary: review proposed maintenance, full-provider scope, per-tenant cutover, quota merge and explicit delayed cleanup, then implement M0-M9 after the user's instruction. This plan does not fabricate approval or reviewer identity.

## AI Agent Recommendation

- Status: PENDING HUMAN REVIEW
- Recommendation: implement Google->Google streamed migration with durable recovery, byte verification, tenant-atomic quota/location cutover, temporary affected-write maintenance and explicit delayed cleanup. Keep native copy optional and other provider pairs behind capabilities.
- Primary risks: incomplete writer fencing, allocation-tree collisions, copied bytes misclassified by capacity sync, interrupted cloud acknowledgements, premature cleanup and overly long tenant cutover transactions.
- Alternative: online delta migration. It reduces write downtime but requires dual routing/change capture and a more complex final reconciliation; defer to a later release.

## Human Final Review

- Status: PENDING
- Decision:
- Reviewer:
- Reviewed at:
- Notes:
