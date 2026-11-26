using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.StorageMigrations;

// Call mutations under the cross-process operation gate. No remote I/O occurs inside cutover transactions.
public sealed partial class StorageMigrationService(IApplicationDbContext db, ICurrentUserService current,
    IStorageMigrationEndpointFactory endpoints, IStorageServiceFactory storageFactory,
    IExternalFolderService folders, IMigrationCheckpointProtector protector, IZipRangeExtractor? zip = null) : IStorageMigrationService
{
    public IReadOnlyList<StorageMigrationPair> SupportedPairs => endpoints.SupportedPairs;
    private void Admin()
    {
        if (current.UserId is null || !string.Equals(current.Role, "SystemAdmin", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException();
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private async Task<StorageMigrationJob> Job(Guid id, CancellationToken ct) => await db.StorageMigrationJobs.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw new StorageMigrationException("MIGRATION_NOT_FOUND");
    private async Task<(StorageProvider Source, StorageProvider Destination)> Providers(StorageMigrationJob job, CancellationToken ct)
    {
        var source = await db.StorageProviders.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == job.SourceProviderId, ct);
        var target = await db.StorageProviders.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == job.DestinationProviderId, ct);
        if (source is null || target is null) throw new StorageMigrationException("PROVIDER_NOT_FOUND");
        if (target.MigrationReadOnly) throw new StorageMigrationException("DESTINATION_READ_ONLY");
        if (!source.IsActive || !target.IsActive || !endpoints.Supports(source.Type, target.Type)) throw new StorageMigrationException("UNSUPPORTED_MIGRATION_PAIR");
        return (source, target);
    }
    public async Task<StorageMigrationView> CreateAsync(Guid source, Guid destination, string requestKey, CancellationToken ct)
    {
        Admin();
        if (source == destination || string.IsNullOrWhiteSpace(requestKey) || requestKey.Length > 128) throw new StorageMigrationException("INVALID_MIGRATION_REQUEST");
        var old = await db.StorageMigrationJobs.SingleOrDefaultAsync(x => x.RequestKey == requestKey, ct);
        if (old is not null)
        {
            if (old.SourceProviderId != source || old.DestinationProviderId != destination) throw new StorageMigrationException("IDEMPOTENCY_CONFLICT");
            return await View(old, ct);
        }
        var job = new StorageMigrationJob { SourceProviderId = source, DestinationProviderId = destination,
            RequestedBy = current.UserId!.Value, RequestKey = requestKey };
        await Providers(job, ct);
        db.StorageMigrationJobs.Add(job); Audit(job, "Created"); await db.SaveChangesAsync(ct); return await View(job, ct);
    }
    public async Task<IReadOnlyList<StorageMigrationView>> ListAsync(CancellationToken ct, int page = 1)
    {
        Admin(); if (page < 1 || page > 100000) throw new StorageMigrationException("INVALID_PAGE");
        var result = new List<StorageMigrationView>();
        foreach (var job in await db.StorageMigrationJobs.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((page - 1) * 50).Take(50).ToListAsync(ct)) result.Add(await View(job, ct));
        return result;
    }
    public async Task<StorageMigrationView> GetAsync(Guid id, CancellationToken ct) { Admin(); return await View(await Job(id, ct), ct); }
    public async Task<IReadOnlyList<object>> ItemsAsync(Guid id, int page, CancellationToken ct)
    {
        Admin(); await Job(id, ct); if (page < 1 || page > 100000) throw new StorageMigrationException("INVALID_PAGE");
        return (await db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.JobId == id).OrderBy(x => x.Id)
            .Skip((page - 1) * 50).Take(50).Select(x => new { x.Id, x.TenantId, x.FileId, x.DocumentVersion,
                x.State, x.SizeBytes, x.ConfirmedBytes, x.Attempts, x.ErrorCode, x.SourceDeleted }).ToListAsync(ct)).Cast<object>().ToArray();
    }
    private async Task<StorageMigrationView> View(StorageMigrationJob j, CancellationToken ct)
    {
        var items = db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.JobId == j.Id);
        var tenants = db.StorageMigrationTenants.IgnoreQueryFilters().Where(x => x.JobId == j.Id);
        return new(j.Id, j.SourceProviderId, j.DestinationProviderId, j.State, j.Revision, j.TotalBytes,
            await items.Where(x => x.State == "Verified").SumAsync(x => (long?)x.SizeBytes, ct) ?? 0,
            await items.SumAsync(x => (long?)x.ConfirmedBytes, ct) ?? 0, await items.CountAsync(ct),
            await items.CountAsync(x => x.State == "Verified", ct), await tenants.CountAsync(ct), await tenants.CountAsync(x => x.CutOver, ct),
            j.GrantBytes, j.ErrorCode, j.Maintenance, j.CleanupAfter, j.CleanupAuthorized);
    }
    private void Audit(StorageMigrationJob j, string action) => db.AuditLogs.Add(new AuditLog {
        UserId = current.UserId ?? j.RequestedBy, Action = "StorageMigration." + action, EntityName = "StorageMigrationJob", EntityId = j.Id,
        Details = $"source={j.SourceProviderId}; destination={j.DestinationProviderId}; state={j.State}" });

    public async Task<StorageMigrationView> ActAsync(Guid id, string action, long revision, CancellationToken ct)
    {
        Admin(); var j = await Job(id, ct);
        if (j.Revision != revision) throw new StorageMigrationException("PREFLIGHT_STALE");
        if (action == "validate" && j.State is "Draft" or "Ready") { j.State = "Validating"; j.ErrorCode = ""; }
        else if (action == "start" && j.State == "Ready")
        {
            if (await db.StorageMigrationJobs.AnyAsync(x => x.Id != j.Id && x.Participating
                && (x.SourceProviderId == j.SourceProviderId || x.DestinationProviderId == j.SourceProviderId
                    || x.SourceProviderId == j.DestinationProviderId || x.DestinationProviderId == j.DestinationProviderId), ct))
                throw new StorageMigrationException("MIGRATION_IN_PROGRESS");
            await NoActiveUploads(j, ct);
            var (source, target) = await Providers(j, ct);
            if (Hash(source.ConfigEncrypted) != j.SourceConfigHash || Hash(target.ConfigEncrypted) != j.DestinationConfigHash)
                throw new StorageMigrationException("PREFLIGHT_STALE");
            // Re-inventory under the gate; no in-flight mutator can publish behind this snapshot.
            await AssertInventory(j, ct);
            await AssertSourceAccounting(j.DestinationProviderId, ct, await db.StorageMigrationTenants.IgnoreQueryFilters().Where(x => x.JobId == j.Id).Select(x => x.TenantId).ToArrayAsync(ct), "DESTINATION");
            if (j.InventoryHash != await Snapshot(j, ct)) throw new StorageMigrationException("PREFLIGHT_STALE");
            await Capacity(j, target, ct);
            var grantReservation = await GrantReservation(j, ct);
            foreach (var provider in new[] { source.Id, target.Id }.Order())
                db.StorageMigrationProviderLocks.Add(new StorageMigrationProviderLock { ProviderId = provider, JobId = j.Id });
            target.MigrationReservedBytes += j.TotalBytes; target.MigrationReservedGrantBytes += grantReservation;
            j.ReservedBytes = j.TotalBytes; j.ReservedGrantBytes = grantReservation;
            source.MigrationReadOnly = true;
            j.Maintenance = true; j.Participating = true; j.State = "Copying";
        }
        else if (action == "pause" && j.State is "Copying" or "Validating" or "Inspecting" or "Cutover" or "Cleaning")
        { j.ResumeState = j.State; j.State = "Paused"; }
        else if (action is "resume" or "retry-failed" && j.State is "Paused" or "Blocked")
        {
            var (source, target) = await Providers(j, ct);
            if (j.ResumeState != "Validating" && (Hash(source.ConfigEncrypted) != j.SourceConfigHash || Hash(target.ConfigEncrypted) != j.DestinationConfigHash))
                throw new StorageMigrationException("CREDENTIAL_IDENTITY_CHANGED");
            j.State = j.ResumeState; j.ErrorCode = "";
            foreach (var item in await db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.JobId == j.Id && x.ErrorCode != "").ToListAsync(ct))
            { item.Attempts = 0; item.ErrorCode = ""; item.RetryAfter = null; }
        }
        else if (action == "cancel" && j.State is not ("Completed" or "CompletedPartial" or "Cleaning" or "Cancelled" or "Migrated"))
        { j.State = "Cancelling"; }
        else if (action == "cleanup" && (j.State == "Migrated" || j.State == "Cancelled" && j.Participating) && j.CleanupAfter <= DateTimeOffset.UtcNow)
        { j.CleanupAuthorized = true; j.State = "Cleaning"; }
        else if (action == "retire-source" && j.State == "Completed")
        {
            if (await db.FileContentVersions.IgnoreQueryFilters().AnyAsync(x => x.ProviderId == j.SourceProviderId && x.PhysicalStorageDeletedAt == null, ct)
                || await db.QuotaAllocations.IgnoreQueryFilters().AnyAsync(x => x.StorageProviderId == j.SourceProviderId, ct)
                || await db.FileUploadSessions.IgnoreQueryFilters().AnyAsync(x => x.ProviderId == j.SourceProviderId && (x.Status == FileUploadStatus.Pending || x.Status == FileUploadStatus.Completing), ct))
                throw new StorageMigrationException("SOURCE_REFERENCES_REMAIN");
            var source = await db.StorageProviders.SingleAsync(x => x.Id == j.SourceProviderId, ct);
            source.IsActive = false; source.Status = "Retired";
        }
        else throw new StorageMigrationException("INVALID_MIGRATION_TRANSITION");
        j.Revision++; Audit(j, action); await db.SaveChangesAsync(ct); return await View(j, ct);
    }
    private async Task NoActiveUploads(StorageMigrationJob j, CancellationToken ct)
    {
        if (await db.FileUploadSessions.IgnoreQueryFilters().AnyAsync(x =>
            (x.ProviderId == j.SourceProviderId || x.ProviderId == j.DestinationProviderId)
            && (x.Status == FileUploadStatus.Pending || x.Status == FileUploadStatus.Completing || x.Status == FileUploadStatus.Uploaded
                || x.Status != FileUploadStatus.Completed && x.StorageCleanedAt == null), ct)
            || await db.LegacyUploadIntents.IgnoreQueryFilters().AnyAsync(x =>
                (x.ProviderId == j.SourceProviderId || x.ProviderId == j.DestinationProviderId)
                && x.Status != "Committed" && x.StorageCleanedAt == null, ct))
            throw new StorageMigrationException("ACTIVE_UPLOADS_MUST_DRAIN");
    }
    private async Task Capacity(StorageMigrationJob j, StorageProvider target, CancellationToken ct)
    {
        var adapter = storageFactory.CreateService(target);
        using var lease = adapter as IDisposable;
        var actual = await adapter.GetProviderQuotaAsync(ct);
        var grants = await db.QuotaAllocations.IgnoreQueryFilters().Where(x => x.StorageProviderId == target.Id && x.OwnerKind == QuotaOwnerKind.Tenant)
            .SumAsync(x => (long?)x.GrantedBytes, ct) ?? 0;
        if (actual.AvailableCapacityBytes < j.TotalBytes + target.MigrationReservedBytes) throw new StorageMigrationException("INSUFFICIENT_PHYSICAL_CAPACITY");
        target.TotalCapacityBytes = actual.TotalCapacityBytes;
        target.ExternalUsedBytes = ProviderCapacity.ExternalUsedFrom(actual.UsedCapacityBytes, target.UsedCapacityBytes + target.MigrationRetainedBytes);
        if (ProviderCapacity.AvailableForGrant(target, grants) < await GrantReservation(j, ct)) throw new StorageMigrationException("INSUFFICIENT_GRANT_CAPACITY");
    }
    private async Task<long> GrantReservation(StorageMigrationJob j, CancellationToken ct)
    {
        var used = await db.FileEntries.IgnoreQueryFilters().Where(x => x.StorageProviderId == j.SourceProviderId && x.Lifecycle != FileLifecycle.Purged)
            .GroupBy(x => x.TenantId).Select(g => new { Tenant = g.Key, Bytes = g.Sum(x => x.SizeBytes) }).ToDictionaryAsync(x => x.Tenant, x => x.Bytes, ct);
        var physical = await db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.JobId == j.Id).GroupBy(x => x.TenantId)
            .Select(g => new { Tenant = g.Key, Bytes = g.Sum(x => x.SizeBytes) }).ToArrayAsync(ct);
        return checked(j.GrantBytes + physical.Sum(x => Math.Max(0, x.Bytes - used.GetValueOrDefault(x.Tenant))));
    }
    private async Task AssertInventory(StorageMigrationJob j, CancellationToken ct)
    {
        if (await db.FileEntries.IgnoreQueryFilters().AnyAsync(f => f.StorageProviderId == j.SourceProviderId && f.Lifecycle != FileLifecycle.Purged
            && !db.QuotaAllocations.IgnoreQueryFilters().Any(a => a.Id == f.QuotaAllocationId && a.StorageProviderId == j.SourceProviderId && a.TenantId == f.TenantId), ct))
            throw new StorageMigrationException("SOURCE_ALLOCATION_MISSING");
        await AssertSourceAccounting(j.SourceProviderId, ct);
        var objects = await db.FileContentVersions.IgnoreQueryFilters().Where(x => x.ProviderId == j.SourceProviderId && x.PhysicalStorageDeletedAt == null)
            .Select(x => new { x.TenantId, x.ObjectKey, x.SizeBytes }).ToListAsync(ct);
        var items = await db.StorageMigrationItems.IgnoreQueryFilters().Where(x => x.JobId == j.Id && !x.IsArtifact).ToListAsync(ct);
        var groups = objects.GroupBy(x => (x.TenantId, x.ObjectKey)).ToArray();
        if (groups.Length != items.Count || groups.Any(g => !items.Any(i => i.TenantId == g.Key.TenantId && i.SourceKey == g.Key.ObjectKey && g.All(v => v.SizeBytes == i.SizeBytes))))
            throw new StorageMigrationException("PREFLIGHT_STALE");
        if (await db.FileEntries.IgnoreQueryFilters().AnyAsync(f => f.StorageProviderId == j.SourceProviderId
            && f.Lifecycle != FileLifecycle.Purged && !db.FileContentVersions.IgnoreQueryFilters().Any(v => v.FileId == f.Id
                && v.DocumentVersion == f.DocumentVersion && v.ProviderId == f.StorageProviderId && v.ObjectKey == f.StorageKey && v.PhysicalStorageDeletedAt == null), ct))
            throw new StorageMigrationException("SOURCE_REFERENCE_INVALID");
    }
    private async Task AssertSourceAccounting(Guid provider, CancellationToken ct, Guid[]? scope = null, string prefix = "SOURCE")
    {
        var allocationScope = db.QuotaAllocations.IgnoreQueryFilters().Where(x => x.StorageProviderId == provider);
        var fileScope = db.FileEntries.IgnoreQueryFilters().Where(x => x.StorageProviderId == provider && x.Lifecycle != FileLifecycle.Purged);
        if (scope is not null) { allocationScope = allocationScope.Where(x => scope.Contains(x.TenantId)); fileScope = fileScope.Where(x => scope.Contains(x.TenantId)); }
        if (await allocationScope.CountAsync(ct) > 100000) throw new StorageMigrationException("INVENTORY_LIMIT_EXCEEDED");
        if (await fileScope.AnyAsync(f => !db.QuotaAllocations.IgnoreQueryFilters().Any(a => a.Id == f.QuotaAllocationId && a.StorageProviderId == provider && a.TenantId == f.TenantId), ct))
            throw new StorageMigrationException(prefix + "_ALLOCATION_MISSING");
        var rows = await allocationScope.ToDictionaryAsync(x => x.Id, ct);
        var used = await fileScope.Where(x => x.QuotaAllocationId != null)
            .GroupBy(x => x.QuotaAllocationId!.Value).Select(g => new { Id = g.Key, Bytes = g.Sum(x => x.SizeBytes) }).ToArrayAsync(ct);
        var expected = rows.Keys.ToDictionary(id => id, _ => 0L);
        foreach (var usage in used)
        {
            Guid? cursor = usage.Id; var seen = new HashSet<Guid>();
            while (cursor is Guid id)
            {
                if (!seen.Add(id) || seen.Count > 128 || !rows.TryGetValue(id, out var row)) throw new StorageMigrationException("INVALID_ALLOCATION_TREE");
                expected[id] = checked(expected[id] + usage.Bytes); cursor = row.ParentAllocationId;
            }
        }
        var childGrants = rows.Values.Where(x => x.ParentAllocationId != null).GroupBy(x => x.ParentAllocationId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.GrantedBytes));
        foreach (var row in rows.Values)
        {
            var root = row; var seen = new HashSet<Guid>();
            while (root.ParentAllocationId is Guid parent)
            {
                if (!seen.Add(root.Id) || seen.Count > 128 || !rows.TryGetValue(parent, out var next) || next.TenantId != row.TenantId)
                    throw new StorageMigrationException("INVALID_ALLOCATION_TREE");
                root = next;
            }
            if (row.RootAllocationId != root.Id || root.OwnerKind != QuotaOwnerKind.Tenant || root.OwnerId != row.TenantId
                || row.GrantedBytes < 0 || row.UsedBytes != expected[row.Id] || row.UsedBytes > row.GrantedBytes
                || row.AllocatedToChildrenBytes != childGrants.GetValueOrDefault(row.Id) || row.AllocatedToChildrenBytes > row.GrantedBytes)
                throw new StorageMigrationException(prefix + "_COUNTER_MISMATCH");
        }
    }
}
