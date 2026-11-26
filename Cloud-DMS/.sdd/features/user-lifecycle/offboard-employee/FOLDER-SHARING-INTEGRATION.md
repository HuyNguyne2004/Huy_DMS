# Employee offboarding → folder sharing integration

Date: 2026-11-01. Scope: future handovers only; no historical share migration.

## Approval and source requirements

The user approved connecting offboarding to the existing folder-sharing flow, then directed
implementation to be reassessed against `.sdd/features/user-lifecycle`.
The applicable business specification is [SPEC.md](SPEC.md), particularly:

| Requirement | Integration behavior |
| --- | --- |
| EARS-05/06 | Preserve the isolated department-shared container, original tree and original author ownership. |
| EARS-07/08 | Keep existing outgoing shares and the core engine's incoming-share cleanup. |
| EARS-12 | Give the designated colleague Viewer access to the handover folder; preserve Employee role and personal quota. |
| EARS-13 | Department-head custody uses existing department drive-management access; no recipient grant is necessary. |
| EARS-14 | Provision the invited Employee and 48-hour activation token; attach the folder grant to that account. Access remains denied until activation. |
| EARS-24 | Recipients can browse and download, but cannot upload, create folders, update/delete files or reshare. Copy-to-personal remains the documented work-continuity workflow; this change does not implement a new copy feature. |

The core engine specification remains responsible for revocation, metadata transfer and outbox events.
Department-administrator offboarding and vacant-lead assignment retain their documented department-shared
management/succession behavior. No additional tenant-administrator sharing rights are introduced.

The older implementation choice in PLAN/TASKS—per-file `FileShare` inserts—is superseded for new
colleague/invitation handovers by one folder-level `ResourceGrant`. The business policy remains
**Read-Only Snapshot**: recipients cannot write. Inherited read access also covers descendants later
added by an authorized manager, as approved in the current chat; the recipient cannot add them.
No existing document review status or human reviewer identity is changed by this report.

## Action record and implementation

1. Read the employee, core-engine, department-administrator and vacant-lead lifecycle specifications,
   relevant plans, and universal-offboarding context; reassess the approved integration against them.
2. Replace new per-file share creation in `OffboardEmployeeCommandHandler` with one user-principal
   Viewer `ResourceGrant` on the newly created handover folder. Increment its authorization version.
3. Keep grant creation, invitation, metadata transfer and audit under the existing database transaction.
   The core transfer engine already emits `DocumentPermissionsChanged` for transferred files; do not
   emit duplicate events or call the HTTP sharing endpoint/nest its mutation transaction.
4. Reject TenantAdmin/SystemAdmin recipients, including mixed-role accounts, and require an eligible
   Employee/DepartmentAdmin recipient. Existing tenant, department and active-account checks remain.
5. Align employee custody's frontend request with EARS-22 by sending the authenticated department
   administrator's user ID. Align result types with the documented backend DTO and clarify read-only
   folder sharing in the modal text.
6. Add a shared-folder browser to View Shared using the existing `/api/drive/shared/children` endpoint.
   It supports shared roots, breadcrumb navigation, nested/empty folders, pagination, download and
   archive-opening callbacks, error states and stale-request suppression. The flat shared-file list
   remains available separately; its filters do not filter the folder browser.
7. Verify the integration through regression tests; record unrelated checkout failures separately.

Backend implementation: `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs`.
Existing `DataHandoverEngine`, `FileAclQuery`, `FileAccessService`, shared-folder queries and sharing
mutation APIs are reused; they were not replaced with an offboarding-specific authorization bypass.
No database schema change, dependency addition, migration or live data mutation.

Frontend implementation is in the separate `Cloud-DMS-FE` repository:

- `src/features/department-admin/components/OffboardEmployeeModal.tsx`
- `src/features/department-admin/DepartmentAdminPortal.tsx`
- `src/features/department-admin/types/departmentAdmin.dto.ts`
- `src/features/user/api/driveApi.ts`
- `src/features/user/components/SharedFolderBrowser.tsx`
- `src/features/user/views/SharedFilesView.tsx`

## Verification

Backend focused command:

```powershell
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter "FullyQualifiedName~OffboardEmployee|FullyQualifiedName~SharedFolder|FullyQualifiedName~SharedFilesTests|FullyQualifiedName~ArchiveAccessTests" -v minimal
```

Focused result: **48 passed, 0 failed**. Coverage includes actual handover grants, nested and empty
folder browsing, future descendants, regular/archive/member downloads through inherited ACLs,
denial of recipient writes/resharing, inactive invitation gating, revocation invalidating an existing
read proof, preservation of independent legacy shares, and repeated requests not creating new handovers.

Full command:

```powershell
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false -v minimal --logger "trx;LogFileName=offboarding-folder-sharing.trx"
```

Full result: **625 total, 622 passed, 3 failed, 0 skipped**. Remaining failures:

- `SharedDriveUploadPermissionTests.Employee_UploadToDepartmentSharedRoot_IsDenied` and
  `OtherDepartmentAdmin_UploadToAnotherDepartmentsShared_IsDenied`: rejection occurs, but the tests
  expect an older generic message instead of the current drive-access diagnostic.
- `AssignVacantDepartmentLeadCommandHandlerTests.Handle_InviteNewDepartmentLead_Email_Success_CreatesUserAndTransfersDataAndSendsEmail`:
  expects no personal quota row, whereas current code creates the zero-quota row described by
  assign-vacant-department-lead SPEC EARS-03c. This integration does not modify that flow.

Two pre-existing CreateEmployee test constructor calls had quota/logger arguments swapped, preventing
test compilation; only those argument orders were corrected. The employee security test now asserts
the current DepartmentAdmin-required denial rather than the obsolete generic message.

Frontend focused command:

```powershell
node tests/offboarding-contracts.mjs
```

Result: **PASS** for actual modal handler custody/colleague/invitation payloads, missing/self-recipient
rejection, actual shared-folder API mapping/pagination, and propagation of revoked-access errors.
These are mocked HTTP contract probes, not browser end-to-end tests.

`npm.cmd run lint` remains blocked by malformed JSX in the untouched
`src/features/tenants/views/TenantStorageView.tsx`. An in-memory TypeScript check isolating that file
reports one further existing error at `src/features/user/views/DriveView.tsx:265` (optional upload
callback invoked without checking it). No diagnostics originate in this integration's changed files.
Those unrelated frontend sources were not edited or silently treated as passing.

Database tests use EF InMemory and mocked provider I/O. Real MySQL transaction rollback, transient
retry/concurrency behavior, SMTP activation delivery, cloud storage and browser interaction remain
integration-verification limits. Repeated-request coverage is not a claim of transient-retry testing.

## Sync-back

Future AI agents should use SPEC for business policy and this report for the current folder-ACL
integration; historical PLAN/TASKS test counts and per-file share details describe the earlier implementation.
Existing historical handovers/file shares are intentionally untouched. No commit, push or deployment
is part of this work.
