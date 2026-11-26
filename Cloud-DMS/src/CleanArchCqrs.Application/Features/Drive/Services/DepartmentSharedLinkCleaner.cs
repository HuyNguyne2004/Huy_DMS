using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Services;

public sealed class DepartmentSharedLinkCleaner(IApplicationDbContext db) : IDepartmentSharedLinkCleaner
{
    public async Task<int> RemoveForFilesAsync(IReadOnlyCollection<Guid> fileIds, CancellationToken ct)
    {
        if (fileIds.Count == 0) return 0;

        var links = await db.DepartmentSharedLinks
            .Where(l => fileIds.Contains(l.FileEntryId))
            .ToListAsync(ct);

        if (links.Count == 0) return 0;

        db.DepartmentSharedLinks.RemoveRange(links);
        return links.Count;
    }

    public async Task<int> RemoveForSharedFolderTreeAsync(Guid folderId, CancellationToken ct)
    {
        // Load all folders in memory (EF InMemory does not support recursive CTEs)
        var allFolders = await db.Folders.IgnoreQueryFilters()
            .Select(f => new { f.Id, f.ParentFolderId })
            .ToListAsync(ct);

        // BFS to collect folder subtree (including the root folder itself)
        var subtree = new HashSet<Guid> { folderId };
        var queue = new Queue<Guid>();
        queue.Enqueue(folderId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in allFolders.Where(f => f.ParentFolderId == current))
            {
                if (subtree.Add(child.Id))
                    queue.Enqueue(child.Id);
            }
        }

        var links = await db.DepartmentSharedLinks
            .Where(l => l.TargetFolderId.HasValue && subtree.Contains(l.TargetFolderId!.Value))
            .ToListAsync(ct);

        if (links.Count == 0) return 0;

        db.DepartmentSharedLinks.RemoveRange(links);
        return links.Count;
    }
}
