# Run the SystemAdmin Google Drive migration feature

1. Stop the API and rebuild it. Apply the four additive migrations: `20261108103754_AddStorageMigrations`, `20261108105600_AddMigrationPreflightProbe`, `20261108122034_AddMigrationProviderLocks` and `20261108123846_AddMigrationSourceDrainState`. Existing `Database:InitializeOnStartup=true` applies pending migrations when the rebuilt API starts. Review `scripts/storage-migration-schema.sql` before application; these migrations were tested in a disposable MySQL database and have not been applied to your database.
2. Keep MySQL/Redis operational. Preserve the ASP.NET Data Protection key ring across API restarts and replicas; it protects resumable upload checkpoints. Use the same application version/configuration on all API/worker instances so every writer participates in the maintenance fence.
3. Configure two active Google Drive providers through the existing SystemAdmin provider screen. Use different Google accounts and private, non-overlapping storage roots. Credentials must allow source reads/deletion and destination creation. Preflight performs its own zero-byte write/cleanup test. No manual cross-account sharing is required by the relay transport.
4. Start API and frontend. Sign in as SystemAdmin, open storage providers, and select **Di chuyển dữ liệu giữa các kho lưu trữ**.
5. Select source/destination, create a draft and select **Kiểm tra điều kiện**. Wait for Ready. Review stored bytes, objects, affected tenants and granted quota. Unfinished uploads, unknown references, invalid credentials, same/overlapping roots or inadequate capacity block the job with an error code.
6. Acknowledge the affected write-maintenance window, then start. The worker copies exact raw/ZIP bytes, verifies them and switches one tenant atomically. Reads remain available; affected writes and background data workers defer. Progress survives page reload/API restart. Pause/cancel requests stop scheduling after the current unit checkpoints.
7. Test original single-file downloads, ZIP tree/member range downloads, whole-folder extraction, shared access/revocation, recycle-bin restore and retained-version access at destination. Existing logical IDs, ownership, permissions and retention dates should remain unchanged.
8. At Migrated, source copies still exist. Source cleanup is separate and unavailable for 24 hours. Type the source name in the UI and explicitly request cleanup only after destination acceptance. The job revalidates destination copies and deletes exact managed source objects; non-empty/unrelated folders and the provider root are preserved/audited.
9. After complete cleanup, optionally select **Ngừng sử dụng kho nguồn**. It retires the source configuration rather than deleting history. A partially cancelled migration finishes as CompletedPartial and cannot retire a source that still owns data.

The source becomes read-only when transfer starts and remains read-only after a full move, preventing new uploads or quota placement there. Cancelling restores source writes for data that remains. After the job closes, explicitly editing/reconnecting a provider clears this drain state if you intend to reuse it. During an active job, credential renewal preserves the state.

## Recovery

- ACTIVE_UPLOADS_MUST_DRAIN: finish/abort existing uploads or let normal recovery reconcile expired sessions; validate again.
- PREFLIGHT_STALE: data or quota changed after validation; validate again before starting. For a control-action revision conflict, refresh the job and retry the action.
- INSUFFICIENT_PHYSICAL_CAPACITY / INSUFFICIENT_GRANT_CAPACITY: the destination must fit both bytes and existing quota commitments; do not reduce users' grants just to make a move succeed.
- MIGRATION_WRITER_BUSY: a fenced operation is finishing; retry later. It does not indicate lost data.
- MIGRATION_STEP_TIMEOUT: repair connectivity or set `StorageMigration__StepTimeoutSeconds` (30..3600, default 300), then resume. Large objects without provider SHA-256 may need streamed full-hash passes.
- Expired/revoked credentials: use the existing provider edit action to renew credentials for the SAME account/root; the migration guard remains active. Changing accounts is rejected. Resume the blocked job after renewal.
- Checksum/source identity changes: keep the source, investigate external changes and resolve the blocker. Never bypass verification or force source deletion.
- Partial cancellation: migrated tenants stay at destination. Only unmoved destination copies are discarded; source cleanup later applies to moved tenants only. Cancellation can leave safe empty destination folders/mappings for reuse.

## Acceptance status

Backend/frontend implementation and automated evidence are recorded in `.sdd/features/system-admin/migrate-storage-provider/EXECUTION.md`. Three tests passed against disposable MySQL 8.4, covering concurrent maintenance fencing, tenant isolation and a real transactional cutover/cleanup with foreign keys. Cloud transport was mocked. Real Google transfers, browser acceptance and forced-crash/multi-replica load testing remain outstanding before production use. No actual user data was moved or deleted during implementation.
