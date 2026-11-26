namespace CleanArchCqrs.Application.Features.UserLifecycle.Services;

/// <summary>
/// Kết quả sau khi đổi phòng cho nhân viên kèm bàn giao tệp vào Kho chung phòng cũ.
/// </summary>
public sealed record EmployeeDepartmentTransferResult(
    Guid UserId,
    Guid FromDepartmentId,
    Guid ToDepartmentId,
    int TransferredFilesCount,
    long TransferredBytes,
    Guid? HandoverFolderId,
    IReadOnlyList<Guid> MaterializedSharedFileIds,
    IReadOnlyList<Guid> PersonalRootFolderIds,
    IReadOnlyList<Guid> PersonalLooseFileIds);

/// <summary>
/// Dịch vụ đổi phòng cho nhân viên: chuyển tệp liên kết Kho chung vào phòng cũ,
/// cập nhật phòng ban, và chuẩn bị để handler gọi physical relocation.
/// Không gọi SaveChanges — caller chịu trách nhiệm commit.
/// </summary>
public interface IEmployeeDepartmentTransferService
{
    Task<EmployeeDepartmentTransferResult> TransferAsync(
        Guid userId,
        Guid targetDepartmentId,
        CancellationToken ct);
}
