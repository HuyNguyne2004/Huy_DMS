using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Services;

/// <inheritdoc cref="IEmployeeDepartmentTransferService"/>
public sealed class EmployeeDepartmentTransferService(
    IApplicationDbContext context,
    IDepartmentSharedLinkMaterializer linkMaterializer,
    IDataHandoverEngine dataHandoverEngine,
    IPendingQuotaRequestCanceller pendingCanceller,
    ICurrentUserService currentUserService) : IEmployeeDepartmentTransferService
{
    public async Task<EmployeeDepartmentTransferResult> TransferAsync(
        Guid userId,
        Guid targetDepartmentId,
        CancellationToken ct)
    {
        // 1. Load user — must be active, must have DepartmentId
        var user = await context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user is null || !user.IsActive)
            return Fail("Tài khoản không tồn tại hoặc đã bị khoá.");

        if (user.DepartmentId is null)
            return Fail("Người dùng chưa được gán phòng ban.");

        // 2. Validate highest role is Employee (not DepartmentAdmin, TenantAdmin, or SystemAdmin)
        var hasElevatedRole = user.UserRoles.Any(ur => ur.Role != null &&
            (ur.Role.Name == "DepartmentAdmin" ||
             ur.Role.Name == "TenantAdmin" ||
             ur.Role.Name == "Admin" ||
             ur.Role.Name == "SystemAdmin"));
        if (hasElevatedRole)
            return Fail(Drive.SharedLinkMessages.TransferLeadNotAllowed);

        // 3. Load target department — must be active, same TenantId
        var targetDept = await context.Departments
            .FirstOrDefaultAsync(d => d.Id == targetDepartmentId, ct);

        if (targetDept is null || !targetDept.IsActive)
            return Fail("Phòng ban đích không tồn tại hoặc đã bị vô hiệu hoá.");

        if (targetDept.TenantId != user.TenantId)
            return Fail("Phòng ban đích không thuộc cùng tổ chức với người dùng.");

        // 4. Target dept != current dept
        if (user.DepartmentId == targetDepartmentId)
            return Fail(Drive.SharedLinkMessages.TransferSameDepartment);

        var oldDeptId = user.DepartmentId.Value;

        // 5. Materialize DepartmentSharedLinks
        var materializeResult = await linkMaterializer.MaterializeAsync(userId, ct);

        // 6. Transfer user assets to old department shared
        var transferRequest = new TransferAssetsRequest(
            TenantId: user.TenantId!.Value,
            SourceUserId: userId,
            SourceUserFullName: user.FullName,
            DestinationDriveKind: DriveKind.DepartmentShared,
            DestinationDriveOwnerId: oldDeptId,
            OwningDepartmentId: oldDeptId);

        var transferResult = await dataHandoverEngine.TransferUserAssetsAsync(transferRequest, ct);

        // 7. Transfer ownership of shared files from old dept
        await dataHandoverEngine.TransferSharedFilesToDepartmentAsync(
            user.TenantId!.Value,
            userId,
            user.FullName,
            oldDeptId,
            ct);

        // 8. Cancel pending quota requests
        await pendingCanceller.CancelPendingForRequesterAsync(
            userId,
            PendingQuotaCancelReasons.DepartmentChanged,
            currentUserService.UserId,
            ct);

        // 9. Update user's department, quota, and authorization version
        user.DepartmentId = targetDepartmentId;
        user.AuthorizationVersion = checked(user.AuthorizationVersion + 1);

        var userQuota = await context.UserStorageQuotas
            .FirstOrDefaultAsync(q => q.UserId == userId, ct);
        if (userQuota is not null)
            userQuota.DepartmentId = targetDepartmentId;

        // 10. Audit log
        context.AuditLogs.Add(new AuditLog
        {
            TenantId = user.TenantId,
            UserId = userId,
            DepartmentId = oldDeptId,
            Action = "TRANSFER_EMPLOYEE_DEPARTMENT",
            EntityName = "User",
            EntityId = userId,
            Details = $"Chuyển nhân viên từ phòng ban {oldDeptId} sang phòng ban {targetDepartmentId}. " +
                      $"Số tệp bàn giao: {materializeResult.FileIds.Count}. " +
                      $"Dung lượng bàn giao: {materializeResult.Bytes} bytes."
        });

        // 11. Return result — include IDs needed for physical relocation
        var personalRootFolderIds = transferResult.RootFoldersToMove
            .Select(f => f.Id).ToList();
        var personalLooseFileIds = transferResult.LooseFilesToMove
            .Select(f => f.Id).ToList();

        return new EmployeeDepartmentTransferResult(
            UserId: userId,
            FromDepartmentId: oldDeptId,
            ToDepartmentId: targetDepartmentId,
            TransferredFilesCount: materializeResult.FileIds.Count,
            TransferredBytes: materializeResult.Bytes,
            HandoverFolderId: transferResult.HandoverFolderId,
            MaterializedSharedFileIds: materializeResult.FileIds,
            PersonalRootFolderIds: personalRootFolderIds,
            PersonalLooseFileIds: personalLooseFileIds);
    }

    private static EmployeeDepartmentTransferResult Fail(string message) =>
        throw new BusinessRuleException(message);
}
