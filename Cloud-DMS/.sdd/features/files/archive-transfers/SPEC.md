# Archive transfers

- Version: 1.1.0
- Status: PENDING HUMAN REVIEW
- Authorization: explicit user feature request in this conversation, 2026-10-30.
- Scope: archive-based batch/folder transfers, database virtual trees, selective range extraction; no in-browser document previews.

## Requirements
- REQ-ARCHIVE-01: WHEN any new single file, multiple files or directory are uploaded through the current UI/API, SHALL create one standard ZIP with Fastest or Store compression, validate canonical relative paths and sizes, and publish its manifest atomically with verified content. The FileEntry storage key is the provider object ID/key; members reference that FileEntry and document version. No separate provider object per member. ZIP is a storage policy; original names and sizes remain visible to users.
- REQ-ARCHIVE-02: WHEN an authorized user browses a package, SHALL return its database manifest without reading storage. Include parent path, name, relative path, directory flag and uncompressed file size. Enforce existing tenant/session/ACL/verified-scan boundaries.
- REQ-ARCHIVE-03: WHEN a whole package/folder upload is downloaded, SHALL stream its stored ZIP directly from the provider using headers-first reads. Do not decompress/repackage or buffer the whole object in server RAM. The browser SHALL offer local extraction with directory permission, or ZIP download when filesystem/raw-deflate APIs are unavailable. A transparent single-file download SHALL return the original file using the selective extraction path in REQ-ARCHIVE-04.
- REQ-ARCHIVE-04: WHEN one member is downloaded, SHALL fetch EOCD, optional ZIP64 metadata, central directory, selected local header/name and selected compressed interval only; stream Store/Deflate decoding with expected-size and CRC verification. Never fall back to a full download or extract an archive to server disk.
- REQ-ARCHIVE-05: SHALL reject traversal/rooted/backslash/duplicate/file-directory-conflict paths, unsupported encryption/methods/symlinks/split archives, mismatched metadata, invalid ranges, response 200 for a range request, changed available ETags, and output exceeding indexed size. Retain existing upload-extension restrictions.
- REQ-ARCHIVE-06: UI SHALL offer file/folder selection under the existing server upload action, without a separate ZIP upload button; offer expandable metadata tree, individual member download, and whole-package download. Standard documents download instead of previewing; package ACL applies to every member, including existing TenantAdmin exclusions. No per-member sharing or editing.
- REQ-ARCHIVE-07: Direct cloud uploads SHALL package selected content in the browser and retain direct transport. Publication SHALL stay Pending until the worker scans the stored ZIP and validates its manifest. Never silently redirect direct upload through server transport or trust a client-supplied manifest.
- REQ-ARCHIVE-08: Existing objects with null ArchiveKind SHALL retain their original download behavior. Do not reinterpret historical ZIP files or migrate cloud objects automatically.

## Implementation boundaries
- Google Drive, OneDrive, S3 and Local support byte-range reads; direct upload remains unavailable for Local. Require actual IRangeObjectStorage capability before accepting a new package. No new NuGet/npm dependencies.
- Preserve existing 100 MiB legacy upload ceiling: both total original file bytes and final ZIP must fit. Up to 1000 files (directory-only packages are allowed), 10000 manifest nodes, paths <=512 characters; central directory <=16 MiB. Limits reject rather than silently splitting packages.
- ZIP64 reader supports 64-bit metadata; the upload ceiling is not expanded to multi-GiB transfers.
- Upload staging uses a temporary DeleteOnClose file, bounded buffers and existing scanner/quota/coordinator/intent lifecycle. Quota charges stored ZIP bytes once; metadata reports original member sizes. Existing scanner coverage/configuration can reject packages below the upload ceiling.
- Server uploads use API-side Fastest compression; browser-to-API data remains uncompressed. Direct uploads use browser-side ZIP32 Store mode because native browser compression APIs do not expose a Fastest level. Store may increase bytes; ZIP does not guarantee space savings. Browser packaging/extraction buffers bounded selections in memory (100 MiB payload limit, plus working copies); it is not a multi-GiB streaming implementation. The modern browser directory picker enumerates files and empty directories, including an entirely empty selected root. Browsers without that API fall back to webkitdirectory; that fallback preserves only directories containing selected files. Explicit directory paths are accepted by the API.
- Reader accepts service-generated comment-free ZIPs. It does not promise arbitrary third-party ZIP/import compatibility. No passwords, solid compression, ZIP import/reindex, per-member ACL, per-member overwrite, or selective subtree repackaging. Folder download means the complete stored package.
- Server packages do not enqueue content/preview indexing after their upload scan. Direct packages enqueue the existing worker for a whole-object security scan and trusted manifest publication, without text extraction or previews. This scan is an upload-verification operation; selective downloads never perform a full GET. SQL manifest supports browsing, not full-text search inside members. Existing legacy preview endpoints are retained for compatibility but are not used by the updated employee/department file UI.
- Already-issued URLs/downloaded copies retain their existing revocation limits. A stream already started may continue after a later ACL change. Streaming CRC failure after response headers aborts the download; clients may see a failed/truncated transfer rather than a JSON error.
- ETag is used conditionally when Drive supplies it. Out-of-band Drive edits are unsupported; CRC/size checks detect ordinary corruption but do not replace a full-package cryptographic verification.

## Shadow plan / action record
1. Verify Google Drive blob Range semantics and existing upload/ACL/scan paths.
2. Add manifest model/configuration and additive migration; keep unrelated pre-existing quota-nullability drift out of migration.
3. Add bounded ZIP writer, range-only parser, Drive/Local range adapters and streamed whole-object download.
4. Add authenticated package/tree/member endpoints, atomic manifest persistence, and UI package/folder browsing.
5. Test path safety, ZIP format interoperability, Store/Deflate, Unicode, ZIP64, exact interval selection, corruption, response range validation and ACL denial; run regression and frontend build.
- No database migration is applied by this implementation task. Local startup migration, if enabled by the user, applies the new migration when the rebuilt API next starts.
- Validation results and remaining external checks: see docs/archive-transfers.md.

## Transparent storage implementation — 2026-11-01

- User authorization: requested removal of the standalone ZIP action, integration into server upload, and transparent ZIP storage/download; subsequently instructed “carry the task”. This records conversational authorization, not a fabricated Human Final Review.
- FileEntries.ArchiveKind is nullable (`file`, `folder`, `batch`); null means legacy. OriginalSizeBytes is nullable until a direct-upload scan publishes the trusted manifest. FileEntry.Name/ContentType describe logical content; FileContentVersion describes physical ZIP content. SizeBytes always charges stored bytes, including lifecycle/quota refunds.
- Migration `20261101000000_AddTransparentArchiveStorage` adds only these two nullable columns. Existing rows stay null; no object rewrite or retention-schema changes. Migration is generated, not applied by the agent.
- Current UI server uploads call `/api/files/packages` with `transparent=true`; legacy `/api/files/upload` also packages single files. Explicit older package clients retain ZIP presentation when transparent is false.
- Upload-session requests carry ArchiveKind; the session's existing ContentType field stores an internal kind marker. Physical provider MIME is application/zip. Completion checks physical MIME, records logical name/kind, and leaves content Pending. The worker builds ArchiveMembers from the captured verified ZIP and atomically publishes Clean plus original size. Session request hashing includes kind.
- Folder/batch records remain FileEntry resources for sharing, moves and deletion; their members are virtual, read-only metadata rather than independent Folder/FileEntry resources. Existing ACL, offboarding/custody, retention and TenantAdmin sharing rules remain attached to the package.
- New browser extraction validates paths, size, format, CRC and parent conflicts, requires permission, and refuses to overwrite existing top-level names. A later corrupt entry can leave newly created directories/files; no rollback of local filesystem writes is promised.
- Shadow plan: integrate upload controls; package both transports; persist logical/physical metadata; restore download behavior; verify format/range/security regressions; update this spec and implementation guide. Action record and exact verification commands are in docs/archive-transfers.md.

## AI Agent Recommendation
- Status: PENDING HUMAN REVIEW
- Recommendation: review new archive transfer workflow and explicit initial limits; validate against an actual configured Drive provider before production acceptance.
- Evidence: implementation, generated migration and automated tests.
- Risks: real Drive/OAuth/ClamAV and browser end-to-end validation require environment credentials/services; small-file compression can increase total bytes; selective extraction uses several range calls, so fewer calls are not guaranteed for individual member downloads.

## Human Final Review
- Status: PENDING
- Decision:
- Reviewer:
- Reviewed at:
