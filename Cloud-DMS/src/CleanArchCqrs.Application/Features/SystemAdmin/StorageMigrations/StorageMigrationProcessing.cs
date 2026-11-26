using System.Security.Cryptography;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.StorageMigrations;

public sealed partial class StorageMigrationService
{
    public Guid? ProcessingJobId { get; private set; }
    public async Task RecordTimeoutAsync(Guid id, CancellationToken ct)
    {
        var j = await Job(id, ct);
        if (j.State is "Copying" or "Validating" or "Inspecting" or "Cutover" or "Cleaning" or "Cancelling")
        { j.ResumeState = j.State; j.State = "Blocked"; j.ErrorCode = "MIGRATION_STEP_TIMEOUT"; j.Revision++; await db.SaveChangesAsync(ct); }
    }
    public async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        var j = await db.StorageMigrationJobs.OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(x =>
            x.State == "Validating" || x.State == "Inspecting" || x.State == "Copying" || x.State == "Cutover"
            || x.State == "Cleaning" || x.State == "Cancelling", ct);
        if (j is null) return false;
        ProcessingJobId = j.Id;
        var runningState = j.State;
        if (j.State == "Copying" && await db.StorageMigrationItems.IgnoreQueryFilters().AnyAsync(x => x.JobId == j.Id && x.State != "Verified" && x.RetryAfter > DateTimeOffset.UtcNow, ct)) return false;
        try
        {
            j.ResumeState = j.State;
            if (j.State == "Cancelling" && !j.Participating && (j.ProbeKey == "" || j.ProbeCleaned)
                && !await db.StorageMigrationItems.IgnoreQueryFilters().AnyAsync(x => x.JobId == j.Id && x.DestinationKey != "", ct))
            { j.State = "Cancelled"; j.Revision++; Audit(j, "Cancelled"); await db.SaveChangesAsync(ct); return true; }
            var (source, target) = await Providers(j, ct);
            if (j.State != "Validating" && (Hash(source.ConfigEncrypted) != j.SourceConfigHash || Hash(target.ConfigEncrypted) != j.DestinationConfigHash))
                throw new StorageMigrationException("CREDENTIAL_IDENTITY_CHANGED");
            using var from = endpoints.Create(source); using var to = endpoints.Create(target);
            if (j.State == "Validating") await Inventory(j, source, target, from, to, ct);
            else if (j.State == "Inspecting") await InspectNext(j, target, from, ct);
            else if (j.State == "Copying") await CopyNext(j, target, from, to, ct);
            else if (j.State == "Cutover") await CutoverNext(j, source, target, ct);
            else if (j.State == "Cleaning") await CleanupNext(j, source, from, ct);
            else if (j.State == "Cancelling") await CancelNext(j, target, to, ct);
            await db.SaveChangesAsync(ct);
            // ExecuteUpdate counter/CAS writes bypass tracking; never carry stale provider values to another unit.
            db.ChangeTracker.Clear();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            // Do not persist exception messages from HTTP/SDKs (may contain OAuth URLs).
            db.ChangeTracker.Clear(); j = await Job(j.Id, ct);
            if (j.State == "Paused" || j.State == "Cancelling" && runningState != "Cancelling") return true;
            j.ErrorCode = e is StorageMigrationException m ? m.Message : "MIGRATION_DEPENDENCY_FAILED";
            var item = await db.StorageMigrationItems.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.JobId == j.Id && x.State != "Verified", ct);
            if (item is not null)
            {
                item.Attempts++; item.ErrorCode = j.ErrorCode;
                if (e is not StorageMigrationException && item.Attempts < 5 && j.State == "Copying")
                {
                    item.RetryAfter = DateTimeOffset.UtcNow.AddSeconds(Math.Pow(2, item.Attempts) + Random.Shared.Next(1, 4));
                    await db.SaveChangesAsync(ct); return true;
                }
            }
            j.ResumeState = runningState; j.State = "Blocked"; j.Revision++;
            Audit(j, "Blocked"); await db.SaveChangesAsync(ct);
        }
        return true;
    }
    private async Task<string> Snapshot(StorageMigrationJob j, CancellationToken ct)
    {
        var tenants = await db.StorageMigrationTenants.IgnoreQueryFilters().Where(x => x.JobId == j.Id).Select(x => x.TenantId).ToArrayAsync(ct);
        if (tenants.Length > 1000 || await db.Folders.IgnoreQueryFilters().CountAsync(x => tenants.Contains(x.TenantId), ct) > 10000)
            throw new StorageMigrationException("INVENTORY_LIMIT_EXCEEDED");
        var allocationScope = db.QuotaAllocations.IgnoreQueryFilters().Where(x => x.StorageProviderId == j.SourceProviderId || x.StorageProviderId == j.DestinationProviderId && tenants.Contains(x.TenantId));
        if (await allocationScope.CountAsync(ct) > 100000) throw new StorageMigrationException("INVENTORY_LIMIT_EXCEEDED");
        var allocations = await allocationScope
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.Version, x.GrantedBytes, x.UsedBytes, x.AllocatedToChildrenBytes, x.ParentAllocationId, x.RootAllocationId }).ToArrayAsync(ct);
        var files = await db.FileEntries.IgnoreQueryFilters().Where(x => x.StorageProviderId == j.SourceProviderId && x.Lifecycle != FileLifecycle.Purged)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.DocumentVersion, x.StorageKey, x.QuotaAllocationId, x.AuthorizationVersion, x.OwnerId, x.FolderId, x.SizeBytes }).ToArrayAsync(ct);
        var artifacts = await db.FilePreviewArtifacts.IgnoreQueryFilters().Where(x => x.ProviderId == j.SourceProviderId)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.ObjectKey, x.Status }).ToArrayAsync(ct);
        var structure = await db.Folders.IgnoreQueryFilters().Where(x => tenants.Contains(x.TenantId)).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.ParentFolderId, x.Name, x.AuthorizationVersion }).ToArrayAsync(ct);
        return Hash(JsonSerializer.Serialize(new { allocations, files, artifacts, structure }));
    }
    private async Task Inventory(StorageMigrationJob j, StorageProvider source, StorageProvider target,
        IStorageMigrationEndpoint from, IStorageMigrationEndpoint to, CancellationToken ct)
    {
        await NoActiveUploads(j, ct);
        var metadataCount = await db.FileContentVersions.IgnoreQueryFilters().CountAsync(x => x.ProviderId == source.Id && x.PhysicalStorageDeletedAt == null, ct)
            + await db.FilePreviewArtifacts.IgnoreQueryFilters().CountAsync(x => x.ProviderId == source.Id, ct)
            + await db.QuotaAllocations.IgnoreQueryFilters().CountAsync(x => x.StorageProviderId == source.Id, ct)
            + await db.ExternalFolders.IgnoreQueryFilters().CountAsync(x => x.StorageProviderId == source.Id, ct);
        if (metadataCount > 100000)
            throw new StorageMigrationException("INVENTORY_LIMIT_EXCEEDED");
        var sourceIdentity = await from.IdentityAsync(ct); var targetIdentity = await to.IdentityAsync(ct);
        j.SourceIdentity = JsonSerializer.Serialize(sourceIdentity); j.DestinationIdentity = JsonSerializer.Serialize(targetIdentity);
        if (sourceIdentity.Authority == targetIdentity.Authority && (sourceIdentity.Account == targetIdentity.Account || sourceIdentity.Root == targetIdentity.Root
            || (await from.RootPathAsync(ct)).Contains(targetIdentity.Root) || (await to.RootPathAsync(ct)).Contains(sourceIdentity.Root)))
            throw new StorageMigrationException("SAME_STORAGE_LOCATION");
        j.SourceConfigHash = Hash(source.ConfigEncrypted); j.DestinationConfigHash = Hash(target.ConfigEncrypted);
        if (!j.ProbeCleaned)
        {
            if (j.ProbeKey == "")
            { j.ProbeKey = await to.PrepareAsync(j.Id, target.RootFolderId, "application/octet-stream", 0, ct); await db.SaveChangesAsync(ct); }
            if (!j.ProbeVerified)
            {
                MigrationObject? probe = null;
                try { probe = await to.InspectAsync(j.ProbeKey, ct); } catch (StorageMigrationObjectNotFoundException) { }
                if (probe is null)
                {
                    var session = await to.BeginAsync(j.ProbeKey, target.RootFolderId, "application/octet-stream", 0, ct);
                    await to.PutAsync(session, 0, 0, [], 0, ct);
                    probe = await to.InspectAsync(j.ProbeKey, ct);
                }
                if (probe.Size != 0) throw new StorageMigrationException("DESTINATION_PROBE_FAILED");
                j.ProbeVerified = true; await db.SaveChangesAsync(ct);
            }
            await to.DeleteAsync(j.ProbeKey, ct); j.ProbeCleaned = true; await db.SaveChangesAsync(ct);
        }
        db.StorageMigrationItems.RemoveRange(await db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.JobId == j.Id).ToListAsync(ct));
        db.StorageMigrationTenants.RemoveRange(await db.StorageMigrationTenants.IgnoreQueryFilters().Where(x => x.JobId == j.Id).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        var versions = await db.FileContentVersions.IgnoreQueryFilters().Where(x => x.ProviderId == source.Id && x.PhysicalStorageDeletedAt == null).ToListAsync(ct);
        var artifacts = await db.FilePreviewArtifacts.IgnoreQueryFilters().Where(x => x.ProviderId == source.Id && x.ObjectKey != "").ToListAsync(ct);
        if (versions.Select(x => (x.ObjectKey, x.TenantId)).Concat(artifacts.Select(x => (x.ObjectKey, x.TenantId)))
            .GroupBy(x => x.ObjectKey).Any(g => g.Select(x => x.TenantId).Distinct().Count() > 1)) throw new StorageMigrationException("CROSS_TENANT_OBJECT_REFERENCE");
        foreach (var group in versions.GroupBy(x => (x.TenantId, x.ObjectKey)))
        {
            var v = group.First();
            if (group.Any(x => x.SizeBytes != v.SizeBytes || x.Hash != v.Hash) || v.ObjectKey.Length > 256) throw new StorageMigrationException("SOURCE_REFERENCE_INVALID");
            db.StorageMigrationItems.Add(new StorageMigrationItem { JobId = j.Id, TenantId = v.TenantId, FileId = v.FileId,
                DocumentVersion = v.DocumentVersion, SourceKey = v.ObjectKey, SizeBytes = v.SizeBytes, Sha256 = v.Hash, ContentType = v.ContentType });
        }
        foreach (var group in artifacts.GroupBy(x => (x.TenantId, x.ObjectKey)))
        {
            if (versions.Any(v => v.ObjectKey == group.Key.ObjectKey)) throw new StorageMigrationException("AMBIGUOUS_ARTIFACT_REFERENCE");
            var a = group.First(); db.StorageMigrationItems.Add(new StorageMigrationItem { JobId = j.Id, TenantId = a.TenantId,
                FileId = a.FileId, DocumentVersion = a.DocumentVersion, SourceKey = a.ObjectKey, IsArtifact = true });
        }
        var tenantIds = versions.Select(x => x.TenantId).Concat(artifacts.Select(x => x.TenantId))
            .Concat(await db.QuotaAllocations.IgnoreQueryFilters().Where(x => x.StorageProviderId == source.Id).Select(x => x.TenantId).ToListAsync(ct))
            .Concat(await db.ExternalFolders.IgnoreQueryFilters().Where(x => x.StorageProviderId == source.Id).Select(x => x.TenantId).ToListAsync(ct)).Distinct();
        foreach (var id in tenantIds) db.StorageMigrationTenants.Add(new StorageMigrationTenant { JobId = j.Id, TenantId = id });
        j.GrantBytes = await db.QuotaAllocations.IgnoreQueryFilters().Where(x => x.StorageProviderId == source.Id && x.OwnerKind == QuotaOwnerKind.Tenant).SumAsync(x => (long?)x.GrantedBytes, ct) ?? 0;
        j.State = "Inspecting"; await db.SaveChangesAsync(ct);
        await AssertInventory(j, ct); j.InventoryHash = await Snapshot(j, ct);
    }
    private async Task InspectNext(StorageMigrationJob j, StorageProvider target, IStorageMigrationEndpoint from, CancellationToken ct)
    {
        var item = await db.StorageMigrationItems.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.JobId == j.Id && x.State == "Pending", ct);
        if (item is not null)
        {
            var info = await from.InspectAsync(item.SourceKey, ct);
            if (!item.IsArtifact && info.Size != item.SizeBytes) throw new StorageMigrationException("SOURCE_CHANGED");
            if (item.Sha256.Length > 0 && info.Sha256 is not null && !item.Sha256.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new StorageMigrationException("SOURCE_HASH_MISMATCH");
            item.SizeBytes = info.Size; item.ContentType = info.MimeType; item.SourceFingerprint = info.Fingerprint;
            item.Sha256 = item.Sha256.Length > 0 ? item.Sha256 : info.Sha256 ?? ""; item.State = "Inspected";
            return;
        }
        if (j.InventoryHash != await Snapshot(j, ct)) throw new StorageMigrationException("PREFLIGHT_STALE");
        await AssertSourceAccounting(j.DestinationProviderId, ct, await db.StorageMigrationTenants.IgnoreQueryFilters().Where(x => x.JobId == j.Id).Select(x => x.TenantId).ToArrayAsync(ct), "DESTINATION");
        foreach (var tenant in await db.StorageMigrationTenants.IgnoreQueryFilters().Where(x => x.JobId == j.Id).Select(x => x.TenantId).ToListAsync(ct))
            await CutoverBudget(j, tenant, ct);
        j.TotalBytes = await db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.JobId == j.Id).SumAsync(x => (long?)x.SizeBytes, ct) ?? 0;
        await Capacity(j, target, ct); j.State = "Ready"; j.Revision++; Audit(j, "Validated");
    }
    private async Task CopyNext(StorageMigrationJob j, StorageProvider target, IStorageMigrationEndpoint from, IStorageMigrationEndpoint to, CancellationToken ct)
    {
        var item = await db.StorageMigrationItems.IgnoreQueryFilters().OrderBy(x => x.Id).FirstOrDefaultAsync(x => x.JobId == j.Id && x.State != "Verified", ct);
        if (item is null) { j.State = "Cutover"; return; }
        j.ErrorCode = ""; item.ErrorCode = ""; item.RetryAfter = null;
        var info = await from.InspectAsync(item.SourceKey, ct);
        if (info.Fingerprint != item.SourceFingerprint || info.Size != item.SizeBytes) throw new StorageMigrationException("SOURCE_CHANGED");
        if (item.DestinationKey == "")
        {
            var adapter = storageFactory.CreateService(target);
            using var storage = adapter as IDisposable;
            // Recreate/reuse the tenant hierarchy before copying. Folder creation is idempotent by logical ID.
            foreach (var node in await db.ExternalFolders.IgnoreQueryFilters().Where(x => x.StorageProviderId == j.SourceProviderId && x.TenantId == item.TenantId).ToListAsync(ct))
                await folders.EnsureFolderAsync(target, adapter, new StorageNode(node.NodeKind, node.NodeId), ct);
            var file = await db.FileEntries.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == item.FileId && x.TenantId == item.TenantId, ct);
            var nodeForFile = file?.FolderId is Guid folder ? StorageNode.ForFolder(folder)
                : file is not null ? StorageNode.DriveRoot(file.DriveKind, file.DriveOwnerId) : new StorageNode(ExternalFolderNodeKind.Tenant, item.TenantId);
            item.ParentKey = await folders.EnsureFolderAsync(target, adapter, nodeForFile, ct);
            item.DestinationKey = await to.PrepareAsync(item.Id, item.ParentKey, item.ContentType, item.SizeBytes, ct);
            await db.SaveChangesAsync(ct); // Persist generated ID BEFORE any cloud creation.
            return;
        }
        MigrationObject? existing = null;
        try { existing = await to.InspectAsync(item.DestinationKey, ct); }
        catch (StorageMigrationObjectNotFoundException) { }
        if (existing is not null && (existing.Size != item.SizeBytes || existing.MimeType != item.ContentType))
            throw new StorageMigrationException("DESTINATION_OBJECT_CONFLICT");
        if (existing is not null && existing.Size == item.SizeBytes)
        {
            var sourceHash = item.Sha256.Length == 0 ? await HashObject(from, info, ct) : item.Sha256;
            var destinationHash = existing.Sha256 ?? await HashObject(to, existing, ct);
            if (!sourceHash.Equals(destinationHash, StringComparison.OrdinalIgnoreCase)) throw new StorageMigrationException("DESTINATION_HASH_MISMATCH");
            var member = await db.ArchiveMembers.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == item.TenantId
                && x.PackageFileId == item.FileId && x.DocumentVersion == item.DocumentVersion && !x.IsDirectory, ct);
            if (member is not null && zip is not null)
            {
                await using var selected = await zip.OpenEntryAsync(new EndpointRanges(to, existing), existing.Key, existing.Size, member.Path, member.SizeBytes, ct);
                if (member.SizeBytes > 0) await selected.ReadExactlyAsync(new byte[1], ct);
            }
            else if (member is null && await db.ArchiveMembers.IgnoreQueryFilters().AnyAsync(x => x.TenantId == item.TenantId
                && x.PackageFileId == item.FileId && x.DocumentVersion == item.DocumentVersion, ct))
            {
                if (existing.Size < 22) throw new StorageMigrationException("INVALID_ARCHIVE_RANGE");
                await using var tail = await to.ReadAsync(existing.Key, existing.Fingerprint, existing.Size - 22, 22, ct);
                var bytes = new byte[22]; await tail.ReadExactlyAsync(bytes, ct);
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x06054b50) throw new StorageMigrationException("INVALID_ARCHIVE_RANGE");
            }
            if ((await from.InspectAsync(item.SourceKey, ct)).Fingerprint != item.SourceFingerprint) throw new StorageMigrationException("SOURCE_CHANGED");
            item.Sha256 = sourceHash; item.ConfirmedBytes = item.SizeBytes; item.State = "Verified"; item.ProtectedSession = null;
            return;
        }
        if (item.ProtectedSession is null)
        {
            item.ProtectedSession = protector.Protect(await to.BeginAsync(item.DestinationKey, item.ParentKey, item.ContentType, item.SizeBytes, ct));
            item.State = "Copying"; await db.SaveChangesAsync(ct); return;
        }
        var session = protector.Unprotect(item.ProtectedSession);
        long offset;
        try { offset = await to.OffsetAsync(session, item.SizeBytes, ct); }
        catch (StorageMigrationException e) when (e.Message == "UPLOAD_SESSION_EXPIRED")
        { item.ProtectedSession = null; item.ConfirmedBytes = 0; return; }
        if (offset < 0 || offset > item.SizeBytes) throw new StorageMigrationException("INVALID_REMOTE_OFFSET");
        var count = (int)Math.Min(Math.Clamp(to.PreferredChunkSize, 256 * 1024, 16 * 1024 * 1024), item.SizeBytes - offset);
        var buffer = new byte[count];
        await using (var stream = await from.ReadAsync(item.SourceKey, item.SourceFingerprint, offset, count, ct))
            await stream.ReadExactlyAsync(buffer, ct);
        item.ConfirmedBytes = await to.PutAsync(session, offset, item.SizeBytes, buffer, count, ct);
        if (item.ConfirmedBytes < offset || item.ConfirmedBytes > offset + count) throw new StorageMigrationException("INVALID_REMOTE_OFFSET");
    }
    private static async Task<string> HashObject(IStorageMigrationEndpoint endpoint, MigrationObject info, CancellationToken ct)
    {
        await using var input = await endpoint.ReadAsync(info.Key, info.Fingerprint, 0, info.Size, ct);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
    }
    private async Task CutoverNext(StorageMigrationJob j, StorageProvider source, StorageProvider target, CancellationToken ct)
    {
        var tenant = await db.StorageMigrationTenants.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.JobId == j.Id && !x.CutOver, ct);
        if (tenant is null)
        {
            if (j.ReservedBytes != 0 || j.ReservedGrantBytes != 0) throw new StorageMigrationException("DESTINATION_RESERVATION_MISMATCH");
            if (await db.FileContentVersions.IgnoreQueryFilters().AnyAsync(x => x.ProviderId == source.Id && x.PhysicalStorageDeletedAt == null, ct)
                || await db.FileEntries.IgnoreQueryFilters().AnyAsync(x => x.StorageProviderId == source.Id && x.Lifecycle != FileLifecycle.Purged, ct)
                || await db.QuotaAllocations.IgnoreQueryFilters().AnyAsync(x => x.StorageProviderId == source.Id, ct)) throw new StorageMigrationException("SOURCE_REFERENCES_REMAIN");
            j.State = "Migrated"; j.Maintenance = false; j.CleanupAfter = DateTimeOffset.UtcNow.AddHours(24);
            j.Revision++; Audit(j, "Migrated"); return;
        }
        var tenantId = tenant.TenantId;
        await CutoverBudget(j, tenantId, ct);
        var items = await db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.JobId == j.Id && x.TenantId == tenantId).ToListAsync(ct);
        if (items.Any(x => x.State != "Verified")) throw new StorageMigrationException("UNVERIFIED_OBJECTS");
        var adapter = storageFactory.CreateService(target);
        using var storage = adapter as IDisposable;
        foreach (var mapping in await db.ExternalFolders.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.StorageProviderId == source.Id).ToListAsync(ct))
            await folders.EnsureFolderAsync(target, adapter, new StorageNode(mapping.NodeKind, mapping.NodeId), ct);
        // An empty logical folder may not yet have a provider mapping.
        foreach (var folder in await db.Folders.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.Id).ToListAsync(ct))
            await folders.EnsureFolderAsync(target, adapter, StorageNode.ForFolder(folder), ct);
        await db.SaveChangesAsync(ct);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry must reload counters after rollback/lost acknowledgement, not reuse mutated tracked values.
            var jobId = j.Id; var tenantRecordId = tenant.Id;
            db.ChangeTracker.Clear();
            j = await Job(jobId, ct);
            (source, target) = await Providers(j, ct);
            tenant = await db.StorageMigrationTenants.IgnoreQueryFilters().SingleAsync(x => x.Id == tenantRecordId, ct);
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            if (await db.StorageMigrationTenants.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.Id == tenant.Id && x.CutOver, ct)) { await tx.RollbackAsync(ct); return; }
            var movedGrants = await db.QuotaAllocations.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.StorageProviderId == source.Id && x.OwnerKind == QuotaOwnerKind.Tenant)
                .SumAsync(x => (long?)x.GrantedBytes, ct) ?? 0;
            var allocationMap = await MergeAllocations(tenantId, source.Id, target.Id, ct);
            db.AuditLogs.Add(new AuditLog { UserId = j.RequestedBy, TenantId = tenantId, EntityName = "StorageMigrationJob", EntityId = j.Id,
                Action = "StorageMigration.AllocationMap", Details = JsonSerializer.Serialize(allocationMap) });
            var versions = await db.FileContentVersions.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.ProviderId == source.Id && x.PhysicalStorageDeletedAt == null).ToListAsync(ct);
            var byKey = items.ToDictionary(x => x.SourceKey);
            foreach (var version in versions)
            {
                if (!byKey.TryGetValue(version.ObjectKey, out var item)) throw new StorageMigrationException("SOURCE_REFERENCE_INVALID");
                version.ProviderId = target.Id; version.ObjectKey = item.DestinationKey;
            }
            var files = await db.FileEntries.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.StorageProviderId == source.Id && x.Lifecycle != FileLifecycle.Purged).ToListAsync(ct);
            foreach (var file in files)
            {
                if (!byKey.TryGetValue(file.StorageKey, out var item)) throw new StorageMigrationException("SOURCE_REFERENCE_INVALID");
                file.StorageProviderId = target.Id; file.StorageKey = item.DestinationKey; file.AuthorizationVersion++;
                if (file.QuotaAllocationId.HasValue) file.QuotaAllocationId = allocationMap[file.QuotaAllocationId.Value];
            }
            var sourceAllocationIds = allocationMap.Keys.ToArray();
            foreach (var tombstone in await db.FileEntries.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.Lifecycle == FileLifecycle.Purged
                && x.QuotaAllocationId != null && sourceAllocationIds.Contains(x.QuotaAllocationId.Value)).ToListAsync(ct))
                if (allocationMap.TryGetValue(tombstone.QuotaAllocationId!.Value, out var mapped)) tombstone.QuotaAllocationId = mapped;
            foreach (var artifact in await db.FilePreviewArtifacts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.ProviderId == source.Id).ToListAsync(ct))
            { artifact.ProviderId = target.Id; artifact.ObjectKey = byKey[artifact.ObjectKey].DestinationKey; }
            var used = files.Sum(x => x.SizeBytes); var physical = items.Sum(x => x.SizeBytes);
            var retained = versions.Sum(x => x.RetainedStagingBytes);
            var extraPhysical = Math.Max(0, physical - used);
            if (db.Database.IsRelational())
            {
                if (await db.StorageProviders.Where(p => p.Id == source.Id && p.UsedCapacityBytes >= used && p.StagingUsedBytes >= retained)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedCapacityBytes, p => p.UsedCapacityBytes - used)
                        .SetProperty(p => p.StagingUsedBytes, p => p.StagingUsedBytes - retained)
                        .SetProperty(p => p.MigrationRetainedBytes, p => p.MigrationRetainedBytes + physical), ct) != 1)
                    throw new StorageMigrationException("SOURCE_COUNTER_MISMATCH");
                if (await db.StorageProviders.Where(p => p.Id == target.Id && p.MigrationReservedBytes >= physical && p.MigrationReservedGrantBytes >= movedGrants + extraPhysical)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedCapacityBytes, p => p.UsedCapacityBytes + used)
                        .SetProperty(p => p.StagingUsedBytes, p => p.StagingUsedBytes + retained)
                        .SetProperty(p => p.MigrationReservedBytes, p => p.MigrationReservedBytes - physical)
                        .SetProperty(p => p.ExternalUsedBytes, p => p.ExternalUsedBytes + extraPhysical)
                        .SetProperty(p => p.MigrationReservedGrantBytes, p => p.MigrationReservedGrantBytes - movedGrants - extraPhysical), ct) != 1)
                    throw new StorageMigrationException("DESTINATION_RESERVATION_MISMATCH");
            }
            else
            {
                if (source.UsedCapacityBytes < used || source.StagingUsedBytes < retained) throw new StorageMigrationException("SOURCE_COUNTER_MISMATCH");
                source.UsedCapacityBytes -= used; target.UsedCapacityBytes += used;
                source.StagingUsedBytes -= retained; target.StagingUsedBytes += retained;
                source.MigrationRetainedBytes += physical; target.MigrationReservedBytes -= physical;
                target.ExternalUsedBytes += extraPhysical; target.MigrationReservedGrantBytes -= movedGrants + extraPhysical;
            }
            j.ReservedBytes -= physical; j.ReservedGrantBytes -= extraPhysical;
            tenant.CutOver = true; j.Revision++; Audit(j, "TenantCutover");
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        });
    }
    private async Task<Dictionary<Guid, Guid>> MergeAllocations(Guid tenant, Guid source, Guid target, CancellationToken ct)
    {
        var old = await db.QuotaAllocations.IgnoreQueryFilters().Where(x => x.TenantId == tenant && x.StorageProviderId == source).ToListAsync(ct);
        var destination = await db.QuotaAllocations.IgnoreQueryFilters().Where(x => x.TenantId == tenant && x.StorageProviderId == target).ToListAsync(ct);
        var map = new Dictionary<Guid, Guid>(); var pending = old.ToList();
        while (pending.Count > 0)
        {
            var eligible = pending.Where(x => x.ParentAllocationId is null || map.ContainsKey(x.ParentAllocationId.Value)).ToArray();
            if (eligible.Length == 0) throw new StorageMigrationException("INVALID_ALLOCATION_TREE");
            foreach (var row in eligible)
            {
                var parent = row.ParentAllocationId is Guid p ? map[p] : (Guid?)null;
                var existing = destination.SingleOrDefault(x => x.OwnerId == row.OwnerId && x.OwnerKind == row.OwnerKind);
                if (existing is null)
                {
                    existing = new QuotaAllocation { TenantId = tenant, OwnerId = row.OwnerId, OwnerKind = row.OwnerKind,
                        StorageProviderId = target, ParentAllocationId = parent, RootAllocationId = parent is null ? Guid.Empty : map[row.RootAllocationId] };
                    if (parent is null) existing.RootAllocationId = existing.Id;
                    destination.Add(existing); db.QuotaAllocations.Add(existing);
                }
                if (existing.ParentAllocationId != parent) throw new StorageMigrationException("ALLOCATION_LINEAGE_CONFLICT");
                if (existing.RootAllocationId != (parent is null ? existing.Id : map[row.RootAllocationId])) throw new StorageMigrationException("ALLOCATION_LINEAGE_CONFLICT");
                existing.GrantedBytes = checked(existing.GrantedBytes + row.GrantedBytes);
                existing.UsedBytes = checked(existing.UsedBytes + row.UsedBytes);
                existing.AllocatedToChildrenBytes = checked(existing.AllocatedToChildrenBytes + row.AllocatedToChildrenBytes); existing.Version++;
                if (existing.UsedBytes > existing.GrantedBytes || existing.AllocatedToChildrenBytes > existing.GrantedBytes) throw new StorageMigrationException("INVALID_ALLOCATION_COUNTERS");
                map.Add(row.Id, existing.Id); pending.Remove(row);
            }
        }
        var rootGrants = old.Where(x => x.OwnerKind == QuotaOwnerKind.Tenant).Sum(x => x.GrantedBytes);
        var job = await db.StorageMigrationJobs.SingleAsync(x => x.SourceProviderId == source && x.Participating, ct);
        job.ReservedGrantBytes -= rootGrants;
        // Remap completed session/intent references as well before deleting allocation rows.
        foreach (var session in await db.FileUploadSessions.IgnoreQueryFilters().Where(x => x.TenantId == tenant && x.QuotaAllocationId != null).ToListAsync(ct))
            if (map.TryGetValue(session.QuotaAllocationId!.Value, out var mapped)) session.QuotaAllocationId = mapped;
        foreach (var intent in await db.LegacyUploadIntents.IgnoreQueryFilters().Where(x => x.TenantId == tenant && x.QuotaAllocationId != null).ToListAsync(ct))
            if (map.TryGetValue(intent.QuotaAllocationId!.Value, out var mapped)) intent.QuotaAllocationId = mapped;
        // Save retargeted references before deleting their old allocation rows (FK Restrict).
        // FileEntries are remapped by the caller; defer allocation deletion to a second flush there.
        foreach (var row in old) db.QuotaAllocations.Remove(row);
        return map;
    }
    private async Task CleanupNext(StorageMigrationJob j, StorageProvider source, IStorageMigrationEndpoint endpoint, CancellationToken ct)
    {
        if (!j.CleanupAuthorized || j.CleanupAfter > DateTimeOffset.UtcNow) throw new StorageMigrationException("CLEANUP_NOT_READY");
        var movedTenants = await db.StorageMigrationTenants.IgnoreQueryFilters().Where(x => x.JobId == j.Id && x.CutOver).Select(x => x.TenantId).ToArrayAsync(ct);
        var item = await db.StorageMigrationItems.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.JobId == j.Id && movedTenants.Contains(x.TenantId) && !x.SourceDeleted, ct);
        if (item is null)
        {
            var mappings = await db.ExternalFolders.IgnoreQueryFilters().Where(x => x.StorageProviderId == source.Id && movedTenants.Contains(x.TenantId)).ToListAsync(ct);
            if (mappings.Count > 0)
            {
                var logical = await db.Folders.IgnoreQueryFilters().Where(x => movedTenants.Contains(x.TenantId)).ToDictionaryAsync(x => x.Id, ct);
                int Depth(ExternalFolder mapping)
                {
                    if (mapping.NodeKind != ExternalFolderNodeKind.Folder) return mapping.NodeKind == ExternalFolderNodeKind.Tenant ? 0 : mapping.NodeKind == ExternalFolderNodeKind.Department ? 1 : 2;
                    var depth = 3; Guid? id = mapping.NodeId; var seen = new HashSet<Guid>();
                    while (id is Guid value && logical.TryGetValue(value, out var folder))
                    { if (!seen.Add(value)) throw new StorageMigrationException("INVALID_FOLDER_TREE"); depth++; id = folder.ParentFolderId; }
                    return depth;
                }
                var mapping = mappings.OrderByDescending(Depth).ThenBy(x => x.Id).First();
                var deleted = mapping.ExternalFolderId != JsonSerializer.Deserialize<StorageMigrationIdentity>(j.SourceIdentity)!.Root
                    && await endpoint.DeleteEmptyFolderAsync(mapping.ExternalFolderId, ct);
                db.AuditLogs.Add(new AuditLog { UserId = j.RequestedBy, TenantId = mapping.TenantId, EntityName = "StorageMigrationJob", EntityId = j.Id,
                    Action = deleted ? "StorageMigration.SourceFolderDeleted" : "StorageMigration.SourceFolderRetained", Details = mapping.ExternalFolderId });
                db.ExternalFolders.Remove(mapping); return;
            }
            j.State = await db.StorageMigrationTenants.IgnoreQueryFilters().AnyAsync(x => x.JobId == j.Id && !x.CutOver, ct) ? "CompletedPartial" : "Completed";
            db.StorageMigrationProviderLocks.RemoveRange(await db.StorageMigrationProviderLocks.Where(x => x.JobId == j.Id).ToListAsync(ct));
            j.Participating = false; j.Revision++; Audit(j, "Completed"); return;
        }
        if (await db.FileContentVersions.IgnoreQueryFilters().AnyAsync(x => x.ProviderId == source.Id && x.ObjectKey == item.SourceKey && x.PhysicalStorageDeletedAt == null, ct)
            || await db.FileEntries.IgnoreQueryFilters().AnyAsync(x => x.StorageProviderId == source.Id && x.StorageKey == item.SourceKey && x.Lifecycle != FileLifecycle.Purged, ct)
            || await db.FilePreviewArtifacts.IgnoreQueryFilters().AnyAsync(x => x.ProviderId == source.Id && x.ObjectKey == item.SourceKey, ct))
            throw new StorageMigrationException("SOURCE_REFERENCES_REMAIN");
        var destinationProvider = (await Providers(j, ct)).Destination;
        var versions = await db.FileContentVersions.IgnoreQueryFilters().Where(x => x.ProviderId == destinationProvider.Id && x.ObjectKey == item.DestinationKey).ToListAsync(ct);
        var intentionallyPurged = versions.Count > 0 && versions.All(x => x.PhysicalStorageDeletedAt != null)
            && !await db.FileEntries.IgnoreQueryFilters().AnyAsync(x => x.StorageProviderId == destinationProvider.Id && x.StorageKey == item.DestinationKey && x.Lifecycle != FileLifecycle.Purged, ct);
        if (!intentionallyPurged)
        {
            using var target = endpoints.Create(destinationProvider);
            var info = await target.InspectAsync(item.DestinationKey, ct);
            if (info.Size != item.SizeBytes || !item.Sha256.Equals(info.Sha256 ?? await HashObject(target, info, ct), StringComparison.OrdinalIgnoreCase))
                throw new StorageMigrationException("DESTINATION_CHANGED_BEFORE_CLEANUP");
        }
        try
        {
            var sourceInfo = await endpoint.InspectAsync(item.SourceKey, ct);
            if (sourceInfo.Fingerprint != item.SourceFingerprint) throw new StorageMigrationException("SOURCE_CHANGED");
            await endpoint.DeleteAsync(item.SourceKey, ct);
        }
        catch (StorageMigrationObjectNotFoundException) { }
        if (db.Database.IsRelational())
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var claimed = await db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.Id == item.Id && !x.SourceDeleted)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.SourceDeleted, true), ct);
                if (claimed == 1 && await db.StorageProviders.Where(p => p.Id == source.Id && p.MigrationRetainedBytes >= item.SizeBytes)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.MigrationRetainedBytes, p => p.MigrationRetainedBytes - item.SizeBytes), ct) != 1)
                    throw new StorageMigrationException("SOURCE_COUNTER_MISMATCH");
                await tx.CommitAsync(ct);
            });
        }
        else { item.SourceDeleted = true; source.MigrationRetainedBytes = checked(source.MigrationRetainedBytes - item.SizeBytes); }
    }
    private async Task CancelNext(StorageMigrationJob j, StorageProvider target, IStorageMigrationEndpoint endpoint, CancellationToken ct)
    {
        if (j.ProbeKey != "" && !j.ProbeCleaned) { await endpoint.DeleteAsync(j.ProbeKey, ct); j.ProbeCleaned = true; return; }
        var moved = await db.StorageMigrationTenants.IgnoreQueryFilters().Where(x => x.JobId == j.Id && x.CutOver).Select(x => x.TenantId).ToArrayAsync(ct);
        var item = await db.StorageMigrationItems.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.JobId == j.Id && !moved.Contains(x.TenantId) && x.DestinationKey != "" && x.State != "Cancelled", ct);
        if (item is not null)
        {
            if (item.ProtectedSession is not null) await endpoint.AbortAsync(protector.Unprotect(item.ProtectedSession), ct);
            await endpoint.DeleteAsync(item.DestinationKey, ct); item.State = "Cancelled"; item.ProtectedSession = null; return;
        }
        target.MigrationReservedBytes -= j.ReservedBytes; target.MigrationReservedGrantBytes -= j.ReservedGrantBytes;
        (await db.StorageProviders.SingleAsync(p => p.Id == j.SourceProviderId, ct)).MigrationReadOnly = false;
        j.ReservedBytes = 0; j.ReservedGrantBytes = 0; j.Maintenance = false; j.State = "Cancelled"; j.Revision++;
        // Partial moves retain provider participation until their source cleanup is explicitly completed.
        j.Participating = moved.Length > 0;
        if (!j.Participating) db.StorageMigrationProviderLocks.RemoveRange(await db.StorageMigrationProviderLocks.Where(x => x.JobId == j.Id).ToListAsync(ct));
        if (j.Participating) j.CleanupAfter = DateTimeOffset.UtcNow.AddHours(24);
        Audit(j, "Cancelled");
    }
    private sealed class EndpointRanges(IStorageMigrationEndpoint endpoint, MigrationObject info) : IRangeObjectStorage
    {
        public Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
            => endpoint.ReadAsync(key, info.Fingerprint, offset, length, ct);
    }
    private async Task CutoverBudget(StorageMigrationJob j, Guid tenant, CancellationToken ct)
    {
        var rows = await db.FileContentVersions.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant && x.ProviderId == j.SourceProviderId && x.PhysicalStorageDeletedAt == null, ct)
            + await db.FileEntries.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant && x.StorageProviderId == j.SourceProviderId, ct)
            + await db.FilePreviewArtifacts.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant && x.ProviderId == j.SourceProviderId, ct)
            + await db.QuotaAllocations.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenant && (x.StorageProviderId == j.SourceProviderId || x.StorageProviderId == j.DestinationProviderId), ct);
        if (rows > 25000) throw new StorageMigrationException("TENANT_CUTOVER_LIMIT_EXCEEDED");
    }
}
