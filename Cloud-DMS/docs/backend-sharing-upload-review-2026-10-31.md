# Backend sharing and upload corrections

## Authorization and scope

User approval in the current chat: "i approve all the solution. Carry on the task".
This authorizes the backend solutions in the preceding reassessment: restore compilation,
carry upload drive scope, support shared-folder navigation, and correct inherited sharing metadata.
No frontend implementation, live database changes, dependency additions, migrations, commit or push.
This record captures chat authorization; it does not claim a separate human code-review sign-off.

## Shadow plan and action record

1. Inspect repository instructions and the current upload, quota, authorization and sharing contracts.
2. Move archive provider validation into the upload handler after allocation selection.
3. Expose optional drive/department scope in regular, packaged and multipart upload APIs.
4. Add grant-aware shared-folder browsing without weakening drive-management ownership.
5. Include active inherited grants in View Shared permissions and sharing metadata.
6. Add regression coverage, build the API, and run the backend suite.

Implementation boundary: relevant controllers, Application handlers, authorization evaluator,
Infrastructure ACL/storage adapter, corresponding tests, and this document.

During verification, two further merge integration problems prevented the intended behavior:
the Google Drive injection constructor was duplicated, and regular uploads passed logical folder
IDs instead of resolving provider folder IDs. Both were corrected. Department-shared authorization
also had an unused effective-owner helper; the evaluator now uses it, and file ACL snapshots carry
the drive kind and owner. This preserves department ownership when an administrator changes.

## API contract

Existing requests remain valid; omitted drive defaults to Personal.

| Endpoint | Added fields / behavior |
| --- | --- |
| `POST /api/files/upload` | Optional multipart fields `drive=personal\|shared`, `departmentId` |
| `POST /api/files/packages` | Same optional multipart scope fields |
| `POST /api/files/upload-sessions` | Optional JSON `drive`, `departmentId`; forwarded into the existing idempotency-hashed command |
| `GET /api/drive/shared/children` | Optional `folderId`, `pageNumber=1`, `pageSize=20` (maximum 100) |

For uploads inside an existing folder, that folder determines drive ownership. For a shared-root
upload, send `drive=shared` and the department ID. The existing drive access service validates management rights.

The new browsing response is `Result<SharedChildrenDto>`:

- `folders`: shared folder nodes with `id`, `name`, `parentId`.
- `files`: the existing paginated `SharedFileListDto`.
- `totalFolders`: number of matching folder candidates.

Folders and files paginate independently using the same page parameters. Without `folderId`, folders
are the highest accessible shared roots, including empty folders; files retain the existing flat
shared-file discovery list so independently shared files do not disappear behind inaccessible parents.
With `folderId`, both lists describe immediate children. Shared roots have `parentId=null` to avoid
exposing inaccessible ancestor IDs. User and team grants inherit through descendants. Expired grants,
deleted ancestors, foreign-tenant folders, cycles, and excluded TenantAdmin participants are rejected.
Folder ACLs/session snapshots are checked and rechecked before returning metadata.

Folder grants continue to use `POST /api/file-access/mutations` with `UpsertFolderGrant` /
`RevokeFolderGrant`, the recipient user/team ID, role, expiration, and `Idempotency-Key` header.
No new sharing mutation mechanism was introduced. `/api/drive/children` retains its drive-owner rules.

View Shared now combines active direct and inherited folder grants when calculating permissions,
shared-at and expiration metadata. Expired direct shares cannot inflate those fields. `FolderId`
is available on the query for immediate-file filtering used by shared navigation.

## Verification

Executed on 2026-10-31:

```powershell
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false -v minimal --logger "trx;LogFileName=backend-approved-fixes.trx"
```

The API and all referenced projects compile. The test host required execution outside the sandbox;
sandbox attempts did not produce usable execution results.

- Full suite: **469 executed, 464 passed, 5 failed, 0 skipped**.
- Relevant classes within that run: **74 passed, 0 failed** (`SharedFilesTests`,
  `SharedFolderBrowsingTests`, `UploadScopeContractTests`, `UploadFlowTests`,
  `ArchiveTransferTests`, `ArchiveAccessTests`, `FolderCommandsTests`, `AccessPolicyEvaluatorDriveTests`).
- Added tests cover inherited Viewer/Editor/Owner metadata, expired direct shares, folder filtering,
  empty shared folders, user/team inheritance, unrelated/missing folders, expired/revoked grants,
  deleted ancestors, revocation during a read, upload scope propagation, invalid scope rejection,
  and archive provider capability checks.
- The retired move-route test fixture now uses an Employee owner rather than its default excluded
  TenantAdmin, so it tests the intended route rejection instead of the administrator exclusion rule.
- `git diff --check` passes. Frontend repository unchanged.

The full suite is **not green**. Remaining failures are outside these corrections:

| Tests | Observed failure |
| --- | --- |
| Offboarding: designated colleague and invited replacement (2) | Tests expect FileShare records; those records are absent. |
| Quota allocation: SetTotal below used / department allocated total (2) | Reduction planner throws "reduction exceeds existing quota". |
| DriveTrash: purge releases recorded allocation (1) | Expected `IQuotaReleaseWriter.ReleaseAsync` call was not observed. |

These are unresolved test failures, not established live-environment diagnoses. The relevant
production offboarding, quota reduction, and purge paths were not changed in this work.
Existing nullable, unused-parameter and obsolete Google credential API warnings remain.

No live MySQL/Redis/Google Drive end-to-end verification or quota data provisioning was performed.
Use a dedicated test environment for that final integration check; older accounts still need valid
quota allocation chains. No deployment or release-readiness claim is made.

## Sync-back

Backend implementation and regression tests are ready for code review. Frontend integration uses
the additive contracts above. Human code-review sign-off and resolution/triage of the five broader
suite failures remain outstanding. Nothing has been committed or pushed.
