using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Services;

public sealed class DepartmentSharedLinkMaterializer(
    IApplicationDbContext db,
    IQuotaAllocationService quotaAllocationService) : IDepartmentSharedLinkMaterializer
{
    public async Task<LinkMaterializeResult> MaterializeAsync(Guid ownerUserId, CancellationToken ct)
    {
        // 1. Load all DepartmentSharedLinks whose linked file is owned by ownerUserId
        var links = await db.DepartmentSharedLinks
            .Include(l => l.FileEntry)
            .Where(l => l.FileEntry.DriveOwnerId == ownerUserId)
            .ToListAsync(ct);

        if (links.Count == 0)
            return new LinkMaterializeResult(Array.Empty<Guid>(), 0L);

        // Group by DepartmentId so we can batch MoveFileQuotaAsync per dept
        var byDept = links.GroupBy(l => l.DepartmentId).ToList();

        var allFileIds = new List<Guid>(links.Count);
        long totalBytes = 0L;

        foreach (var group in byDept)
        {
            var deptId = group.Key;
            var groupFileIds = new List<Guid>();

            foreach (var link in group)
            {
                var file = link.FileEntry;
                file.DriveKind = DriveKind.DepartmentShared;
                file.DriveOwnerId = deptId;
                file.OwningDepartmentId = deptId;
                file.FolderId = link.TargetFolderId;
                file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);

                groupFileIds.Add(file.Id);
                totalBytes += file.SizeBytes;
            }

            // 3. Move quota for this group's files
            await quotaAllocationService.MoveFileQuotaAsync(
                QuotaOwnerKind.User, ownerUserId,
                QuotaOwnerKind.DepartmentShared, deptId,
                groupFileIds,
                ct);

            allFileIds.AddRange(groupFileIds);
        }

        // 4. Remove all processed links
        db.DepartmentSharedLinks.RemoveRange(links);

        return new LinkMaterializeResult(allFileIds, totalBytes);
    }
}
