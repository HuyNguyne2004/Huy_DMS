using System;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

/// <summary>
/// Kết quả trả về sau khi hoàn tất quy trình vô hiệu hóa nhân viên và bàn giao tài liệu về Kho chung phòng ban.
/// </summary>
public record OffboardEmployeeResultDto(
    Guid OffboardedUserId,
    Guid TargetUserId,
    string TargetUserName,
    EmployeeHandoverScenario Scenario,
    Guid HandoverFolderId,
    string HandoverFolderName,
    int TransferredFilesCount,
    long TransferredBytes,
    int TransferredFoldersCount,
    int AbortedUploadSessionsCount,
    long ReclaimedQuotaBytes,
    DateTime OffboardedAt
);

