# Sharing and upload implementation follow-up — 2026-10-31

This report covers only the backend corrections implemented after reviewing the merged
multi-provider folder-tree and archive changes. It supplements the historical Task 7 report;
it does not replace that report or describe a new frontend implementation.

## Compilation and upload routing

- Removed the obsolete `proof.Provider` access in `UploadArchiveCommandHandler`.
  Upload authorization no longer returns a provider.
- Archive provider validation now runs in `UploadFileCommandHandler` after quota placement
  selects the allocation and provider. Archive transfers retain Google Drive/Local support.
  The capability check uses the same provider as the actual upload.
- Removed a duplicate `GoogleDriveStorageService(DriveService)` constructor.
- Regular and archive uploads now resolve their physical destination through
  `IExternalFolderService.EnsureFolderAsync`, using either `StorageNode.ForFolder` or
  `StorageNode.DriveRoot`. Logical folder GUIDs are no longer passed directly to storage.

Relevant files:

- `src/CleanArchCqrs.Application/Features/Files/Archives/ArchiveCommands.cs`
- `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadFileCommandHandler.cs`
- `src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs`

## Upload API scope

Optional drive scope is now forwarded through all three upload entry points:

| Endpoint | Added request fields |
| --- | --- |
| `POST /api/files/upload` | Multipart `drive`, `departmentId` |
| `POST /api/files/packages` | Multipart `drive`, `departmentId` |
| `POST /api/files/upload-sessions` | JSON `drive`, `departmentId` |

`drive` accepts `personal` or `shared`, case-insensitively; omission defaults to Personal.
Invalid drive strings are rejected before dispatch. Department-shared root uploads require
`drive=shared` and the department ID. Existing parent folders determine the upload's drive;
the existing drive access service validates management rights.

`UploadArchiveCommand` carries the same scope into `UploadFileCommand`. Multipart scope is
forwarded to `BeginMultipartUploadCommand`, whose existing idempotency hash includes it.

Relevant files:

- `src/CleanArchCqrs.API/Controllers/FilesController.cs`
- `src/CleanArchCqrs.API/Controllers/ArchiveTransfersController.cs`
- `src/CleanArchCqrs.Application/Features/Files/Archives/ArchiveCommands.cs`

## Shared-folder browsing

Added `GET /api/drive/shared/children`, backed by `GetSharedChildrenQueryHandler`.
This is separate from owned-drive browsing; `/api/drive/children` retains its ownership rules.

Parameters:

- `folderId`: optional shared folder to browse.
- `pageNumber`: defaults to 1.
- `pageSize`: defaults to 20; accepted range 1–100.

The response is `Result<SharedChildrenDto>` containing:

- `folders`: nodes with `id`, `name`, and `parentId`.
- `files`: the existing paginated `SharedFileListDto`.
- `totalFolders`: matching folder candidate count.

Without `folderId`, folder results are the highest accessible shared roots, including empty
folders. Root folder nodes use `parentId=null` rather than exposing inaccessible ancestors.
The root file result retains the existing flat shared-file discovery list, including files
independently shared from otherwise inaccessible folders.

With `folderId`, results describe immediate child folders and shared files in that folder.
Folders and files paginate independently using the same page parameters.

Visibility supports active user/team folder grants and inherited grants. Missing or foreign-tenant
folders, expired grants, deleted ancestors, hierarchy cycles, and excluded TenantAdmin participants
are denied or omitted. Folder ACLs and session snapshots are checked, then rechecked before
returning metadata to detect a grant revocation during the read.

Folder grant mutations continue to use the existing `/api/file-access/mutations` endpoint with
`UpsertFolderGrant` or `RevokeFolderGrant`; no alternative sharing mutation mechanism was added.

Relevant files:

- `src/CleanArchCqrs.API/Controllers/DriveController.cs`
- `src/CleanArchCqrs.Application/Features/Drive/Queries/GetSharedChildren/GetSharedChildrenQuery.cs`

## View Shared metadata and drive ownership

`GetSharedFilesQueryHandler` now includes active inherited folder grants when calculating
write/delete permissions, permission level, sharing date, and expiration metadata. Expired direct
shares are excluded from metadata calculation. The query also accepts `FolderId` for the immediate
file filtering used by shared-folder navigation.

`AccessPolicyEvaluator` now invokes its existing drive-aware effective-owner helper. Personal
ownership remains user-based; department-shared ownership follows the current department
administrator rather than the original uploader. `FileAclQuery` now includes drive kind and
drive owner in file resource snapshots so this rule is available during authorization.

Relevant files:

- `src/CleanArchCqrs.Application/Features/Files/Queries/GetSharedFiles/GetSharedFilesQuery.cs`
- `src/CleanArchCqrs.Application/Common/Authorization/AccessPolicyEvaluator.cs`
- `src/CleanArchCqrs.Infrastructure/Security/FileAclQuery.cs`

## Regression coverage and results

Added coverage for:

- Inherited Viewer/Editor/Owner permissions, sharing metadata, and expired direct shares.
- Shared-folder roots, empty folders, user/team inheritance, invalid folders and pagination.
- Grant expiration/revocation, deleted ancestors, and revocation during a read.
- Scope propagation through regular, batch, package and multipart upload controllers.
- Invalid drive rejection and archive capability checks against the allocated provider.

The legacy move-route test fixture now uses an eligible Employee owner rather than its default
excluded TenantAdmin, so the test reaches the intended retired-route rejection.

Verification command:

```powershell
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false -v minimal --logger "trx;LogFileName=backend-approved-fixes.trx"
```

Results on 2026-10-31:

- API and referenced projects compile.
- Relevant workflow classes: **74 passed, 0 failed**.
- Full suite: **469 executed, 464 passed, 5 failed, 0 skipped**.
- `git diff --check` passed for the implementation changes.

Relevant classes: `SharedFilesTests`, `SharedFolderBrowsingTests`, `UploadScopeContractTests`,
`UploadFlowTests`, `ArchiveTransferTests`, `ArchiveAccessTests`, `FolderCommandsTests`, and
`AccessPolicyEvaluatorDriveTests`.

The five remaining full-suite failures are separate from these corrections:

| Area | Observed failure |
| --- | --- |
| Offboarding — designated colleague and invited replacement (2) | Expected FileShare records are absent. |
| Quota allocation — SetTotal below used / department allocated total (2) | Reduction planner rejects the requested reduction. |
| Folder purge — recorded allocation release (1) | Expected quota release writer call is not observed. |

These are unresolved test observations, not confirmed live-environment root causes. The related
offboarding, quota-reduction and purge production paths were not modified in this implementation.
The full suite is not green.

No frontend changes, database migrations, live data provisioning, or dependency additions were
made. Live MySQL/Redis/Google Drive end-to-end verification remains outstanding.
