# Task 7 Report

**Status:** DONE (all reviewer rounds applied)

**Commits:** e81349a (initial), b353bec (handler wiring), d40019b (reviewer fixes round 2), d7d7b94 (report), 9997cbe (reviewer fixes round 3)

**Test count:** 338 passed, 0 failed, 0 skipped

## What was done

### New files
- `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaPlacementService.cs` — interface with `PickAsync` and `IsUploadLockedAsync`
- `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaPlacementService.cs` — implementation: FIFO pick across leaf allocations, ChainFreeBytes = min(Granted−Used) over chain, IsUploadLocked checks UsedBytes >= QuotaBytes at all 3 levels
- `src/CleanArchCqrs.API/Controllers/DriveScopeParser.cs` — parses null/"personal"/"shared" (case-insensitive)
- `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaPlacementServiceTests.cs` — 8 fact tests + 9 theory cases for DriveScopeParser

### Modified files
- `IMultipartObjectStorage.cs` — `BeginAsync` now takes `string? parentFolderId`
- `GoogleDriveStorageService.cs` — passes `parentFolderId` to `CreateResumableSessionAsync`
- `OneDriveStorageService.cs` — passes `parentFolderId` to `CreateUploadSessionUrlAsync`
- `S3StorageService.cs` — ignores `parentFolderId` (key-based)
- `MultipartUploadService.cs` — adds `Drive`/`DepartmentId` to `BeginMultipartUploadCommand` and requestHash; resolves DriveRef + PickAsync at Begin; passes `parentFolderId` from `EnsureFolderAsync` to `BeginAsync`; saves `QuotaAllocationId` on session; reserves quota via `ReserveAllocationAsync` at Complete (not Begin); abort skips quota release for allocation-based sessions
- `UploadFileCommand.cs` — adds `Drive` (`DriveKind.Personal`) and `DepartmentId` fields
- `UploadQuota.cs` — adds `ReserveAllocationAsync` and `ReleaseAllocationAsync` (allocation chain-aware)
- `MySqlQuotaReleaseWriter.cs` — delegates to `ReleaseAllocationAsync` when `QuotaAllocationId != null`; legacy path kept for seed data
- `AllocateDepartmentSharedQuotaCommand.cs` — uses `IQuotaPlacementService.IsUploadLockedAsync`
- `GetDepartmentSharedQuotaQuery.cs` — uses `IQuotaPlacementService.IsUploadLockedAsync`
- `ApplicationServiceExtensions.cs` — registers `IQuotaPlacementService → QuotaPlacementService`
- `QuotaAllocationCommandsTests.cs` — updated constructor call for `AllocateDepartmentSharedQuotaCommandHandler`
- `S3ReadIntegrationTests.cs` — updated `BeginAsync` calls to include `null` parentFolderId

### Handler wiring (b353bec)
- `UploadAuthorization.cs` — removed `StorageProvider` join; changed return type to `(FileAccessContext, User, Proof)`; added `IDriveAccessService` constructor param; replaced `acl.ResolveFolderAsync` folder check with `EnsureCanManageAsync` (throws `DriveAccessDeniedException` → mapped to `AuthorizationChangedException`)
- `UploadFileCommandHandler.cs` — added `IDriveAccessService`, `IQuotaPlacementService`, `IExternalFolderService` (now 11 params); removed `EnsureCloudFolderAsync`, `StorageProviderIdOverride`, and old quota checks (BƯỚC 1 block); drive resolution via `EnsureCanManageAsync` (folder path) or `ResolveAsync` (no folder); `PickAsync` selects allocation; `EnsureFolderAsync(StorageNode)` maps to physical folder; `ReserveAllocationAsync` at commit; `FileEntry.QuotaAllocationId`, `DriveKind`, `DriveOwnerId` written
- `FileUploadSecurityTests.cs` — updated to new constructor, new error message assertions, and ExternalFolders-based folder routing tests
- `DirectCloudUploadTests.cs` — updated UploadAuthorization and MultipartUploadService constructors
- `QuotaGrantExpiryUploadBlockTests.cs` — updated constructor; assertion updated from "Hết dung lượng cá nhân" to "Đã vượt hạn mức lưu trữ"
- `ApiRuntimeIntegrationTests.cs` — updated constructors; StorageUsedBytes assertion reverted to 37 (quota reserved at Begin, not Complete — per spec)

### Reviewer fixes (d40019b)

**CRITICAL fixes:**
- `MultipartUploadService.BeginAsync` — `ReserveAllocationAsync(allocation.Id, command.SizeBytes, ct)` now called INSIDE the transaction (before `ReserveStagingAsync`); quota is reserved at Begin per spec.
- `MultipartUploadService.AbortAsync` — when `session.QuotaAllocationId.HasValue`, calls `ReleaseAllocationAsync(id, session.ReservedBytes, ct)` (releases quota reserved at Begin).
- `MultipartUploadService.CompleteAsync` — no longer calls `ReserveAllocationAsync` again; instead releases over-reservation if `actual < reserved` via `ReleaseAllocationAsync(id, ReservedBytes - head.SizeBytes, token)`.
- `ApiRuntimeIntegrationTests.cs` — reverted StorageUsedBytes assertion from 32 back to 37.

**MINOR fixes:**
- `UploadFileCommand.cs` — removed dead `StorageProviderIdOverride` property.
- `QuotaPlacementService.cs` — added `IgnoreQueryFilters()` to all DB queries (`PickAsync`, `IsUploadLockedAsync`, `ComputeChainFreeBytesAsync`, `LoadRootCreatedAtsAsync`).

**New unit tests (9 new facts, 337 total):**
- `QuotaPlacementServiceTests`: `Pick_FollowsSpecExample_2GBToFirstProvider_Then500MBToSecond`, `Pick_NotLocked_WhenOnlyOnePartOverused_ButAggregateNotExceeded`
- `UploadFlowTests` (new file): `Upload_ByTenantAdmin_Rejected`, `Upload_ToSharedDrive_ByEmployee_Denied`, `Upload_RecordsAllocationDriveAndProvider`, `Upload_CreatesPhysicalPathOnChosenProvider`, `Upload_WhenTenantsOriginalProviderInactive_UsesNextAllocation`, `Upload_IntoSharedFolderCreatedByFormerAdmin_ByCurrentAdmin_Succeeds`, `PurgeFile_ReleasesToRecordedAllocationChain`

**New integration tests (MySQL):**
- `AllocationReserveIntegrationTests` (new file): `ConcurrentReserves_OnPartWithRoomForOne_ExactlyOneSucceeds`, `Reserve_FailsWhenAncestorPartFull`

## Concerns

- **`ReserveAllocationAsync` zero-bytes case**: When `bytes = 0` the chain walk still proceeds but no ExecuteUpdate is issued; this is safe and consistent with the staging methods.

- **IsLocked semantics**: Implemented as `UsedBytes >= QuotaBytes` (locked when exactly at quota), per the brief. `QuotaAllocationPlanner.IsLocked` uses `>` which is for pre-upload checks with actual file size; `IsUploadLockedAsync` uses direct `>=` comparison for the locked-flag query.
