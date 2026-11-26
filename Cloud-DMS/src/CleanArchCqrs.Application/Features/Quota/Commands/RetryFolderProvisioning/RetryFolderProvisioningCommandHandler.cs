using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Commands.RetryFolderProvisioning;

/// <summary>
/// T-35: gọi lại đúng <see cref="IAccountFolderProvisioningService"/> dùng chung với 3 handler tạo account và
/// worker retry. Policy <c>user.manage</c> được cấp cho cả TenantAdmin/DepartmentAdmin nên handler tự khoanh
/// phạm vi (chống IDOR): SystemAdmin mọi tài khoản; TenantAdmin trong tenant của mình; DepartmentAdmin trong
/// phòng ban của mình. Ngoài phạm vi → trả "không tìm thấy" (không lộ sự tồn tại của tài khoản).
/// </summary>
public class RetryFolderProvisioningCommandHandler
    : IRequestHandler<RetryFolderProvisioningCommand, Result<FolderProvisioningResultDto>>
{
    private const string NotFoundMessage = "Không tìm thấy tài khoản.";

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAccountFolderProvisioningService _folderProvisioning;

    public RetryFolderProvisioningCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IAccountFolderProvisioningService folderProvisioning)
    {
        _context = context;
        _currentUserService = currentUserService;
        _folderProvisioning = folderProvisioning;
    }

    public async Task<Result<FolderProvisioningResultDto>> Handle(
        RetryFolderProvisioningCommand request,
        CancellationToken cancellationToken)
    {
        var target = await _context.Users
            .AsNoTracking()
            .Where(u => u.Id == request.UserId)
            .Select(u => new { u.Id, u.TenantId, u.DepartmentId })
            .FirstOrDefaultAsync(cancellationToken);

        if (target == null || !await IsInCallerScopeAsync(target.TenantId, target.DepartmentId, cancellationToken))
        {
            return Result<FolderProvisioningResultDto>.Failure(NotFoundMessage);
        }

        var outcome = await _folderProvisioning.ProvisionAsync(target.Id, cancellationToken);

        var state = await _context.Users
            .AsNoTracking()
            .Where(u => u.Id == target.Id)
            .Select(u => u.ProvisioningState)
            .FirstAsync(cancellationToken);

        if (outcome == FolderProvisioningOutcome.Failed)
        {
            return Result<FolderProvisioningResultDto>.Failure(
                "Tạo folder trên dịch vụ lưu trữ thất bại. Hệ thống sẽ tự động thử lại định kỳ.");
        }

        return Result<FolderProvisioningResultDto>.Success(
            new FolderProvisioningResultDto(target.Id, outcome.ToString(), state.ToString()));
    }

    private async Task<bool> IsInCallerScopeAsync(Guid? targetTenantId, Guid? targetDepartmentId, CancellationToken ct)
    {
        switch (_currentUserService.Role)
        {
            case QuotaAccountRoles.SystemAdmin:
                return true;
            case QuotaAccountRoles.TenantAdmin:
                return _currentUserService.TenantId.HasValue && targetTenantId == _currentUserService.TenantId;
            case QuotaAccountRoles.DepartmentAdmin:
                var callerDepartmentId = _currentUserService.DepartmentId;
                if (!callerDepartmentId.HasValue && _currentUserService.UserId.HasValue)
                {
                    // Cùng cách CreateEmployeeCommandHandler: claim DepartmentId có thể chưa có ngay sau self-setup.
                    callerDepartmentId = await _context.Users
                        .Where(u => u.Id == _currentUserService.UserId.Value)
                        .Select(u => u.DepartmentId)
                        .FirstOrDefaultAsync(ct);
                }

                return callerDepartmentId.HasValue && targetDepartmentId == callerDepartmentId;
            default:
                return false;
        }
    }
}
