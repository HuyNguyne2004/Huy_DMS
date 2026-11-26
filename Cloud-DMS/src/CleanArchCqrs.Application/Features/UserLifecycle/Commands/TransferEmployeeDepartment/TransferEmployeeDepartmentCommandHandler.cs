using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.UserLifecycle.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.TransferEmployeeDepartment;

public sealed class TransferEmployeeDepartmentCommandHandler(
    IApplicationDbContext context,
    IEmployeeDepartmentTransferService transferService,
    IHandoverPhysicalRelocator physicalRelocator,
    IAccountFolderProvisioningService folderProvisioning,
    ICurrentUserService currentUserService,
    IStorageServiceFactory storageServiceFactory,
    ILogger<TransferEmployeeDepartmentCommandHandler> logger,
    IAuthorizationMutationCoordinator? coordinator = null)
    : IRequestHandler<TransferEmployeeDepartmentCommand, Result<EmployeeDepartmentTransferResult>>
{
    public async Task<Result<EmployeeDepartmentTransferResult>> Handle(
        TransferEmployeeDepartmentCommand request,
        CancellationToken cancellationToken)
    {
        // Authorization: only TenantAdmin or SystemAdmin
        var callerRole = currentUserService.Role;
        if (callerRole != "TenantAdmin" && callerRole != "Admin" && callerRole != "SystemAdmin")
            return Result<EmployeeDepartmentTransferResult>.Failure("Không đủ quyền thực hiện thao tác này.");

        // Load user to validate TenantId
        var user = await context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);

        if (user is null)
            return Result<EmployeeDepartmentTransferResult>.Failure($"Không tìm thấy người dùng '{request.UserId}'.");

        if (user.TenantId != request.TenantId)
            return Result<EmployeeDepartmentTransferResult>.Failure("Người dùng không thuộc tổ chức này.");

        EmployeeDepartmentTransferResult transferResult;
        try
        {
            transferResult = await transferService.TransferAsync(
                request.UserId, request.TargetDepartmentId, cancellationToken);
        }
        catch (BusinessRuleException ex)
        {
            return Result<EmployeeDepartmentTransferResult>.Failure(ex.Message);
        }

        await context.SaveChangesAsync(cancellationToken);

        // Physical relocation after DB commit (best-effort)
        var relocateRequest = new HandoverRelocationRequest(
            TenantId: request.TenantId,
            DepartmentId: transferResult.FromDepartmentId,
            OldAdminId: request.UserId,
            NewAdminId: null,
            HandoverFolderId: transferResult.HandoverFolderId,
            RootFolderIdsToMove: transferResult.PersonalRootFolderIds,
            LooseFileIdsToMove: transferResult.PersonalLooseFileIds,
            SharedFileIds: transferResult.MaterializedSharedFileIds,
            DeleteOldAdminRoot: false,
            HandoverDriveKind: DriveKind.DepartmentShared,
            HandoverDriveOwnerId: transferResult.FromDepartmentId);

        var outcome = await physicalRelocator.RelocateAsync(relocateRequest, CancellationToken.None);

        if (outcome.Failed == 0)
        {
            // Delete old UserRoot ExternalFolder records and physical folder
            var userRootMappings = await context.ExternalFolders
                .Where(ef =>
                    ef.TenantId == request.TenantId &&
                    ef.NodeKind == ExternalFolderNodeKind.UserRoot &&
                    ef.NodeId == request.UserId)
                .ToListAsync(CancellationToken.None);

            foreach (var mapping in userRootMappings)
            {
                try
                {
                    var provider = await context.StorageProviders.AsNoTracking()
                        .FirstOrDefaultAsync(p => p.Id == mapping.StorageProviderId, CancellationToken.None);
                    if (provider is null) continue;

                    var storage = storageServiceFactory.CreateService(provider);
                    await storage.DeleteFolderAsync(mapping.ExternalFolderId, CancellationToken.None);
                    context.ExternalFolders.Remove(mapping);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex,
                        "TransferEmployeeDepartment: xoá thư mục gốc người dùng {UserId} trên provider {ProviderId} thất bại.",
                        request.UserId, mapping.StorageProviderId);
                }
            }

            if (userRootMappings.Count > 0)
            {
                try
                {
                    await context.SaveChangesAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "TransferEmployeeDepartment: SaveChanges sau xoá ExternalFolder UserRoot thất bại.");
                }
            }

            // Provision new folder for user under new department
            await folderProvisioning.ProvisionAsync(request.UserId, CancellationToken.None);
        }
        else
        {
            logger.LogWarning(
                "TransferEmployeeDepartment: Physical relocation có {FailedCount} lỗi cho người dùng {UserId}. " +
                "Giữ nguyên thư mục cũ; folder mới sẽ được tạo lần upload tiếp theo.",
                outcome.Failed, request.UserId);
        }

        // Đồng bộ Scope phòng ban mới lên Redis
        if (coordinator != null)
        {
            var deptScopeKey = $"department:{request.TargetDepartmentId}";
            var deptHashKey = ComputeHash256($"transfer-employee:{request.UserId:N}:{request.TargetDepartmentId:N}");
            await coordinator.ExecuteAsync(
                new MutationRequest(deptScopeKey, deptHashKey, deptHashKey),
                currentUserService.UserId ?? Guid.Empty,
                _ => Task.CompletedTask,
                cancellationToken);
        }

        return Result<EmployeeDepartmentTransferResult>.Success(transferResult);
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
