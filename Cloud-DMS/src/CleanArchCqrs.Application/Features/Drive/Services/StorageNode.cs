using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Identifies a logical node in the folder tree (tenant, department, user root, department shared root, or folder).
/// </summary>
public sealed record StorageNode(ExternalFolderNodeKind Kind, Guid Id)
{
    /// <summary>
    /// Returns the drive-root node for the given drive kind and owner.
    /// Personal → UserRoot; DepartmentShared → DepartmentSharedRoot.
    /// </summary>
    public static StorageNode DriveRoot(DriveKind drive, Guid driveOwnerId) => drive switch
    {
        DriveKind.Personal => new StorageNode(ExternalFolderNodeKind.UserRoot, driveOwnerId),
        DriveKind.DepartmentShared => new StorageNode(ExternalFolderNodeKind.DepartmentSharedRoot, driveOwnerId),
        _ => throw new ArgumentOutOfRangeException(nameof(drive), drive, null)
    };

    /// <summary>Returns the node for an ordinary folder (by its internal folder id).</summary>
    public static StorageNode ForFolder(Guid folderId) =>
        new StorageNode(ExternalFolderNodeKind.Folder, folderId);
}
