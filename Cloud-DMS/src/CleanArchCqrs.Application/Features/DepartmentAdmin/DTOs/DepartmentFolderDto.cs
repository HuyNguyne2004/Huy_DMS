namespace CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;

public record DepartmentFolderDto(
    Guid Id,
    string Name,
    Guid? ParentFolderId,
    Guid? DepartmentId,
    Guid? OwnerId,
    DateTime CreatedAt,
    string? OwnerName = null,
    bool IsPersonal = false,
    string? DriveKind = null
);
