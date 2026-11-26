namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;

public sealed record OffboardDepartmentAdminResultDto(
    Guid OffboardedUserId,
    Guid? TargetUserId,
    Guid? HandoverFolderId,
    string? HandoverFolderName,
    int TransferredFilesCount,
    long TransferredBytes,
    int TransferredFoldersCount,
    Guid? SharedFolderId,
    int SharedFilesCount,
    long SharedBytes,
    long QuotaToNewLeadBytes,
    long QuotaToSharedBytes,
    int AbortedUploadSessionsCount,
    bool IsNewDepartmentLeadAssigned,
    DateTime OffboardedAt);
