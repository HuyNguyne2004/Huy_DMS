namespace CleanArchCqrs.Application.Features.Drive.Services;

public interface IDepartmentSharedLinkCleaner
{
    /// <summary>Removes links for the given file IDs. Does NOT call SaveChanges.</summary>
    Task<int> RemoveForFilesAsync(IReadOnlyCollection<Guid> fileIds, CancellationToken ct);

    /// <summary>Removes links whose TargetFolderId is inside the given folder subtree (DepartmentShared). Does NOT call SaveChanges.</summary>
    Task<int> RemoveForSharedFolderTreeAsync(Guid folderId, CancellationToken ct);
}
