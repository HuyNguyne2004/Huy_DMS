# Transparent ZIP storage — implementation and local test guide

Updated 2026-11-01. Specification: `.sdd/features/files/archive-transfers/SPEC.md`.

## Current behavior

**Tải qua Server** offers **Chọn tệp** and **Chọn thư mục**. There is no standalone ZIP upload button. Every selection, including one ordinary file, becomes one standard ZIP before provider storage. Server transport sends original files to the API, which uses Fastest compression. Direct transport packages in the browser using ZIP Store mode and uploads through the existing cloud session; it does not silently fall back to server transport. Store avoids CPU-heavy compression but does not save space. Even Fastest may increase bytes for small/precompressed content.

The database separates logical content from physical storage:

- `FileEntry.Name` and `ContentType`: original logical name/type. Folder/batch content uses a folder marker.
- `ArchiveKind`: `file`, `folder`, `batch`, or null for legacy objects.
- `OriginalSizeBytes`: total original file bytes; null until a direct package is verified.
- `SizeBytes`: physical ZIP bytes used by existing quota, replacement and purge accounting.
- `FileContentVersion`: physical object ID/key, ZIP MIME, size, scan status and document version.
- `ArchiveMembers`: tenant/package/version-scoped paths, parents, names, directory flags and original sizes.

Server upload scans the ZIP and persists the trusted manifest with the content version. Direct completion records a Pending version. The document worker downloads that object once for its existing security scan, validates ZIP structure/paths/extensions/limits and publishes Clean plus manifest and original size atomically. It does not generate previews or extracted document text. A configured worker and verified ClamAV archive coverage remain required. Permission-only events do not rescan an already-clean transparent archive.

Folder/batch uploads appear as virtual containers, and single files retain original names. These containers remain FileEntry resources: sharing, custody/offboarding, retention, moves and deletion operate on the package. Members are read-only virtual metadata with package ACLs. TenantAdmin sharing exclusions remain. Ordinary database folders are separate resources and keep their existing create/navigation flow.

Tree browsing reads MySQL only. A transparent single-file download decodes its sole member and returns the original filename. A selected member reads only ZIP end metadata, central directory, local header/name and compressed payload through HTTP ranges; Store/Deflate decoding verifies size and CRC. No selective download performs a full GET or extracts to server disk. Provider resources stay alive until the returned stream is disposed.

Whole-folder/batch downloads stream the complete stored ZIP. The browser requests destination-directory permission and extracts locally when File System Access and raw-deflate APIs are available. Unsupported browsers receive a ZIP download. Local extraction rejects unsafe/conflicting paths and existing top-level names, verifies size/CRC before writing each file, and never overwrites old files. Cancellation stops the operation. A later failure can leave newly created files/directories; filesystem rollback is not promised. Choosing a nested virtual folder does not create a subset ZIP.

Legacy objects have null ArchiveKind and retain their existing raw download behavior. Historical ZIPs are not silently treated as compressed single files. No existing cloud objects are rewritten.

## Providers and limits

Google Drive, OneDrive, S3 and Local implement selective byte ranges. Local still has no direct-cloud upload transport. New archive uploads require actual `IRangeObjectStorage` capability. Cloud adapters reject ignored ranges (200), incorrect intervals, unsupported content encodings and changed available ETags; no full-download fallback is used. OneDrive obtains a trusted Graph preauthenticated URL and performs Range requests against that URL. S3 uses SDK ByteRange plus conditional ETag matching.

Both original payload and final ZIP are bounded by 100 MiB; scanner coverage/configuration can impose stricter constraints. Maximum 1000 files, 2000 supplied directory paths, 10000 manifest nodes, 512-character paths and 16 MiB central directory. The older `/files/upload` route keeps its 20-file transport cap. Browser packaging and extraction buffer bounded selections in memory, including working copies; this is not a multi-GiB streaming browser implementation. Direct browser ZIP writer/inspector/local extractor use comment-free ZIP32. The server range reader also supports ZIP64 metadata. No new npm or NuGet dependency was introduced.

Modern directory selection preserves empty directories. The webkitdirectory fallback can preserve only folders represented by files. No previews, arbitrary third-party ZIP import, passwords, solid compression, per-member sharing/editing or independent member mutation.

## Run and test locally

1. Stop the API in Visual Studio and rebuild it.
2. Review/apply the additive migration `20261101000000_AddTransparentArchiveStorage` after existing migrations (including `20261030152944_AddArchiveMembers`). It adds only two nullable FileEntries columns. When `Database:InitializeOnStartup=true`, starting the rebuilt API applies pending migrations. The agent did not apply a migration or modify the live database for this task.
3. Keep MySQL, Redis, configured storage and malware scanning operational. Enable/run the document worker for direct-upload verification. Do not bypass failed/pending scan states.
4. Start API with F5 and frontend with `npm.cmd run dev`. Current frontend build has a pre-existing TenantStorageView JSX blocker described below.
5. Upload one text file through **Tải qua Server → Chọn tệp**. Confirm its original name and original byte size; download and compare its contents.
6. Upload several files. Confirm one virtual batch container; browse and download each member.
7. Use **Tải qua Server → Chọn thư mục** for nested files and an empty subfolder. Confirm original folder name, metadata-only tree browsing and member downloads.
8. Download the whole folder, grant destination access and compare extracted paths/bytes. In an unsupported browser confirm ZIP fallback. Repeat with a destination already containing that root; extraction must refuse overwrite.
9. Upload one/multiple files using **Tải lên Cloud (Direct)**. Confirm direct session transport, Pending state until scan, then original-name download/tree after Clean publication.
10. Share a container with an eligible colleague, repeat tree/member/download checks, revoke and confirm subsequent access is denied. Verify TenantAdmin exclusions. Confirm existing raw files and old explicit ZIP packages still download as before.

## API contracts

- `POST /api/files/packages`: multipart files, matching relativePaths, optional directories, physical .zip name, folderId, compression=fastest|store and `transparent=true` for logical presentation. Optional false preserves older explicit-package clients. Directory-only packages are valid.
- `POST /api/files/upload`: packages any non-empty selection, including a single file, while preserving the response envelope and 20-file cap.
- `POST /api/files/upload-sessions`: logical fileName, physical ZIP sizeBytes and archiveKind=file|folder|batch, plus existing folder/replacement/idempotency fields. API default kind is file; old in-flight sessions remain recognizable. Session ContentType holds the internal kind marker; physical provider MIME and completion validation use application/zip.
- Existing upload-session complete/abort/part endpoints retain their routes. Direct completion does not trust a client manifest.
- `GET /api/files/{id}/archive`: authenticated current-version database tree.
- `GET /api/files/{id}/archive/{memberId}/download`: authenticated selective member download; no client-controlled storage offset/key.
- `GET /api/files/{id}/download`: original content for transparent single files; stored ZIP for folders/batches; existing raw behavior for legacy entries.
- File listings, shared listings, drive children, move/rename responses, trash and expiring-file listings carry archiveKind/originalSizeBytes so download UI can select the correct behavior.

## Action record and verification

Scope authorized by the user's instruction to integrate ZIP into server upload, preserve transparent download semantics, and subsequent “carry the task”. No commit/push, credentials change, database execution, live cloud upload or historical object migration was performed for this task. Pre-existing workspace changes were preserved. A conversational execution instruction is not recorded as a fabricated Human Final Review.

Implemented: upload controls, server packaging, direct browser packaging, trusted worker manifest publication, logical/physical metadata, additive migration, original-file download, local folder extraction, provider ranges, relevant DTO propagation and regression checks.

Verification commands from backend root (temporary output avoids locking the user's running API):

```powershell
$out = Join-Path $env:TEMP 'clouddms-transparent-tests'
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false -p:UseAppHost=false "-p:OutDir=$out" --logger 'trx;LogFileName=transparent-storage.trx' --results-directory "$env:TEMP/clouddms-transparent-results" -v minimal
```

Frontend commands:

```powershell
node tests/storage-compression.mjs
node tests/folder-creation-contracts.mjs
node tests/offboarding-contracts.mjs
npm.cmd run lint
```

Automated checks cover Store/Deflate, original single-file download, legacy compatibility, unsafe paths/duplicates, empty folders, corruption and overwrite refusal, exact cloud ranges/no fallback, stable ETags, direct completion ZIP MIME/logical name/Pending publication and existing quota/replacement behavior. An independent local .NET probe successfully read a browser-generated ZIP and selectively extracted its member; the browser codec successfully restored a .NET Fastest ZIP.

Remaining acceptance checks: real Google Drive/OneDrive/S3 credentials and CORS, live ClamAV/worker publication, MySQL migration execution and interactive browser permission/download behavior. These were not claimed as tested by unit tests or fake HTTP responses. Selective downloads use several API requests; fewer requests and storage savings are not guaranteed for every access pattern.

Known unrelated regression blockers: two SharedDriveUploadPermissionTests expect older generic denial messages, and AssignVacantDepartmentLeadCommandHandlerTests expects no quota row despite the current zero-quota-row behavior. Frontend `npm.cmd run lint` reports unmatched JSX in TenantStorageView.tsx at lines 469/1370. Stubbing only that malformed component in a temporary in-memory compiler host yields zero other TypeScript diagnostics; this is a limited check, not a successful full frontend build.

Final test totals are recorded after the final verification run below.
Final verification (2026-11-01): archive/upload/range/multipart focused suite **56 passed, 0 failed**; main backend regression **641 passed, 3 unrelated failures (644 total)**. Separate CloudDms.UnitTests authorization suite **52 passed, 2 failures (54 total)**: TenantAdminCanReadTenantMetadataWithoutContentAccess and TenantAdminCanPurgeOnlyBinnedFiles expect Allow, while the unchanged evaluator explicitly denies those permission aliases. No authorization behavior was changed by transparent storage. Frontend codec and both contract scripts pass; the limited in-memory TypeScript check has zero diagnostics. Full frontend lint remains blocked by the existing TenantStorageView JSX errors.
