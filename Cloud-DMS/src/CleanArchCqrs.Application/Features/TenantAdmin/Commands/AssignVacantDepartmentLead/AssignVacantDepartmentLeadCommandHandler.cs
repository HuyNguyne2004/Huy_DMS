using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data;
using System.Security.Cryptography;
using System.Text;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.AssignVacantDepartmentLead;

/// <summary>
/// Handler xử lý quy trình Bổ nhiệm Trưởng phòng cho Phòng ban Khuyết Lead & Chuyển giao Kho Tạm giữ nguyên trạng.
/// Tuân thủ Clean Architecture và ranh giới quyền hạn: TenantAdmin bàn giao nguyên trạng files và quota cũ.
/// </summary>
public class AssignVacantDepartmentLeadCommandHandler : IRequestHandler<AssignVacantDepartmentLeadCommand, Result<AssignVacantDepartmentLeadResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly IPendingQuotaRequestCanceller _pendingCanceller;
    private readonly IQuotaNotificationService _quotaNotifier;
    private readonly IDataHandoverEngine _dataHandoverEngine;
    private readonly IHandoverPhysicalRelocator _physicalRelocator;
    private readonly IAccountFolderProvisioningService _folderProvisioning;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly ILogger<AssignVacantDepartmentLeadCommandHandler> _logger;
    private readonly IIdentitySync _identitySync;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public AssignVacantDepartmentLeadCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IPendingQuotaRequestCanceller pendingCanceller,
        IQuotaNotificationService quotaNotifier,
        IDataHandoverEngine dataHandoverEngine,
        IHandoverPhysicalRelocator physicalRelocator,
        IAccountFolderProvisioningService folderProvisioning,
        IQuotaAllocationService quotaAllocationService,
        ILogger<AssignVacantDepartmentLeadCommandHandler> logger,
        IIdentitySync? identitySync = null,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _emailService = emailService;
        _pendingCanceller = pendingCanceller;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _invitationIssuer = invitationIssuer ?? new NoOpInvitationIssuer();
        _coordinator = coordinator;
        _quotaNotifier = quotaNotifier;
        _dataHandoverEngine = dataHandoverEngine;
        _physicalRelocator = physicalRelocator;
        _folderProvisioning = folderProvisioning;
        _quotaAllocationService = quotaAllocationService;
        _logger = logger;
    }

    public async Task<Result<AssignVacantDepartmentLeadResultDto>> Handle(
        AssignVacantDepartmentLeadCommand request,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromDays(100));
        var ct = deadline.Token;

        // 1. Kiểm tra IDOR và bảo vệ phân vùng Tenant (EARS-09)
        if (_currentUserService.TenantId.HasValue && _currentUserService.TenantId.Value != request.TenantId)
        {
            return Result<AssignVacantDepartmentLeadResultDto>.Failure("Không có quyền thao tác trên tổ chức khác.");
        }

        IReadOnlyList<QuotaRequest> cancelledRequests = Array.Empty<QuotaRequest>();
        AssignVacantDepartmentLeadResultDto? resultDto = null;
        string? invitationTokenString = null;
        string? errorMessage = null;
        bool capturedIsInternalPromotion = false;

        // Variables captured for post-commit work
        Guid capturedNewAdminId = Guid.Empty;
        Guid? capturedHandoverFolderId = null;
        Guid capturedVacantLeadId = Guid.Empty;
        IReadOnlyList<Guid> capturedRootFolderIds = Array.Empty<Guid>();
        IReadOnlyList<Guid> capturedLooseFileIds = Array.Empty<Guid>();
        bool capturedHasVacantLead = false;

        var strategy = _context.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                // 2. Tìm kiếm phòng ban (EARS-01, EARS-10)
                var department = await _context.Departments
                    .FirstOrDefaultAsync(d => d.Id == request.DepartmentId && d.TenantId == request.TenantId, ct);

                if (department == null || !department.IsActive)
                {
                    errorMessage = "Phòng ban không tồn tại hoặc hiện đang bị vô hiệu hóa.";
                    return;
                }

                // 3. Kiểm tra trạng thái khuyết Lead (EARS-02)
                var hasActiveAdmin = await _context.Users
                    .AnyAsync(u => u.DepartmentId == department.Id
                                && u.TenantId == request.TenantId
                                && u.IsActive
                                && u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin"), ct);

                if (hasActiveAdmin)
                {
                    errorMessage = $"Phòng ban '{department.Name}' hiện đã có Trưởng phòng quản lý. Mỗi phòng ban chỉ được bổ nhiệm một Trưởng phòng.";
                    return;
                }

                // Mở Database Transaction nguyên tử (NFR-TX-01)
                await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                try
                {
                    User newAdmin;
                    bool isInternalPromotion = false;

                    if (request.TargetUserId.HasValue && request.TargetUserId.Value != Guid.Empty)
                    {
                        // =========================================================================
                        // HÌNH THỨC 1: THĂNG CHỨC NHÂN VIÊN NỘI BỘ (EARS-03a, EARS-11)
                        // =========================================================================
                        isInternalPromotion = true;

                        var targetUser = await _context.Users
                            .Include(u => u.UserRoles)
                                .ThenInclude(ur => ur.Role)
                            .FirstOrDefaultAsync(u => u.Id == request.TargetUserId.Value && u.TenantId == request.TenantId, ct);

                        if (targetUser == null || !targetUser.IsActive || targetUser.DepartmentId != department.Id)
                        {
                            await transaction.RollbackAsync(ct);
                            errorMessage = "Nhân sự được chỉ định thăng chức phải là nhân viên đang hoạt động trong cùng phòng ban.";
                            return;
                        }

                        // Gán vai trò DepartmentAdmin nếu chưa có
                        var deptAdminRole = await _context.Roles.FirstOrDefaultAsync(r => r.Name == "DepartmentAdmin", ct);
                        if (deptAdminRole == null)
                        {
                            await transaction.RollbackAsync(ct);
                            errorMessage = "Vai trò 'DepartmentAdmin' chưa được định nghĩa trong hệ thống.";
                            return;
                        }

                        // Gỡ bỏ vai trò cũ trước khi thăng chức lên DepartmentAdmin
                        var oldRoles = await _context.UserRoles
                            .Where(ur => ur.UserId == targetUser.Id && ur.RoleId != deptAdminRole.Id)
                            .ToListAsync(ct);

                        if (oldRoles.Count > 0)
                        {
                            _context.UserRoles.RemoveRange(oldRoles);
                        }

                        var oldRolesInNav = targetUser.UserRoles
                            .Where(ur => ur.RoleId != deptAdminRole.Id)
                            .ToList();
                        foreach (var r in oldRolesInNav)
                        {
                            targetUser.UserRoles.Remove(r);
                        }

                        if (!targetUser.UserRoles.Any(ur => ur.RoleId == deptAdminRole.Id))
                        {
                            var newDeptAdminUserRole = new UserRole
                            {
                                Id = Guid.NewGuid(),
                                UserId = targetUser.Id,
                                RoleId = deptAdminRole.Id,
                                User = targetUser,
                                Role = deptAdminRole
                            };
                            _context.UserRoles.Add(newDeptAdminUserRole);
                            targetUser.UserRoles.Add(newDeptAdminUserRole);
                        }

                        // Tăng AuthorizationVersion để làm mới quyền tức thì (NFR-SEC-01)
                        targetUser.AuthorizationVersion = checked(targetUser.AuthorizationVersion + 1);
                        targetUser.UpdatedAt = DateTime.UtcNow;

                        // Session revocation is now handled by the Auth service (SSO port).
                        cancelledRequests = await _pendingCanceller.CancelPendingForRequesterAsync(
                            targetUser.Id, PendingQuotaCancelReasons.RoleChanged, _currentUserService.UserId, ct);

                        newAdmin = targetUser;
                    }
                    else if (!string.IsNullOrWhiteSpace(request.NewAdminEmail))
                    {
                        // =========================================================================
                        // HÌNH THỨC 2: MỜI TRƯỞNG PHÒNG MỚI QUA EMAIL (EARS-03b, EARS-13)
                        // =========================================================================
                        isInternalPromotion = false;
                        var normalizedEmail = request.NewAdminEmail.Trim().ToLowerInvariant();

                        var existingUser = await _context.Users
                            .IgnoreQueryFilters()
                            .Include(u => u.UserRoles)
                            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, ct);

                        if (existingUser != null && existingUser.IsActive)
                        {
                            await transaction.RollbackAsync(ct);
                            errorMessage = $"Email '{request.NewAdminEmail}' đã tồn tại trong hệ thống. Vui lòng chọn người dùng có sẵn hoặc sử dụng email khác.";
                            return;
                        }

                        var deptAdminRole = await _context.Roles.FirstOrDefaultAsync(r => r.Name == "DepartmentAdmin", ct);
                        if (deptAdminRole == null)
                        {
                            await transaction.RollbackAsync(ct);
                            errorMessage = "Vai trò 'DepartmentAdmin' chưa được định nghĩa trong hệ thống.";
                            return;
                        }

                        // All accounts go through invitation-first flow (spec §2: no self-registration).
                        // IsActive=true so Auth can process acceptance; Ready=false in Auth prevents login until accepted.
                        if (existingUser != null)
                        {
                            // Tái sử dụng danh tính (Reactivation): Giữ nguyên UserId cũ để đồng bộ 1-1 với Auth Service
                            newAdmin = existingUser;
                            newAdmin.FirstName = request.NewAdminFirstName!.Trim();
                            newAdmin.LastName = request.NewAdminLastName!.Trim();
                            newAdmin.PhoneNumber = string.IsNullOrWhiteSpace(request.NewAdminPhoneNumber) ? null : request.NewAdminPhoneNumber.Trim();
                            newAdmin.TenantId = request.TenantId;
                            newAdmin.DepartmentId = department.Id;
                            newAdmin.IsActive = true;
                            newAdmin.EmailConfirmed = false;
                            newAdmin.CreatedByUserId = _currentUserService.UserId;
                            newAdmin.AuthorizationVersion = checked(newAdmin.AuthorizationVersion + 1);
                            newAdmin.UpdatedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            newAdmin = new User
                            {
                                Id = Guid.NewGuid(),
                                Email = request.NewAdminEmail.Trim(),
                                FirstName = request.NewAdminFirstName!.Trim(),
                                LastName = request.NewAdminLastName!.Trim(),
                                PhoneNumber = string.IsNullOrWhiteSpace(request.NewAdminPhoneNumber) ? null : request.NewAdminPhoneNumber.Trim(),
                                TenantId = request.TenantId,
                                DepartmentId = department.Id,
                                IsActive = true,
                                EmailConfirmed = false,
                                CreatedByUserId = _currentUserService.UserId
                            };

                            await _context.Users.AddAsync(newAdmin, ct);
                        }

                        var hasDeptAdminRole = newAdmin.UserRoles.Any(ur => ur.RoleId == deptAdminRole.Id);
                        if (!hasDeptAdminRole)
                        {
                            var newUserRole = new UserRole
                            {
                                Id = Guid.NewGuid(),
                                UserId = newAdmin.Id,
                                RoleId = deptAdminRole.Id
                            };
                            newAdmin.UserRoles.Add(newUserRole);
                            _context.UserRoles.Add(newUserRole);
                        }

                        invitationTokenString = await _invitationIssuer.IssueAsync(newAdmin, "DepartmentAdminInvitation", TimeSpan.FromHours(48), ct);

                        // Phải SaveChanges user trước khi gọi engine vì engine truy vấn user
                        if (department.VacantLeadUserId.HasValue)
                        {
                            await _context.SaveChangesAsync(ct);
                        }
                    }
                    else
                    {
                        await transaction.RollbackAsync(ct);
                        errorMessage = "Vui lòng chọn duy nhất một hình thức: Thăng chức nhân viên nội bộ hoặc Mời Trưởng phòng mới qua Email.";
                        return;
                    }

                    // =========================================================================
                    // CHUYỂN GIAO KHO TÀI LIỆU TẠM GIỮ — TRẠNG THÁI INTERIMHOLD (EARS-04b)
                    // =========================================================================
                    long quotaToNewLeadBytes = 0;
                    IReadOnlyList<Guid> rootFolderIdsToMove = Array.Empty<Guid>();
                    IReadOnlyList<Guid> looseFileIdsToMove = Array.Empty<Guid>();
                    Guid? vacantLeadHandoverFolderId = null;
                    int transferredFilesCount = 0;
                    long transferredBytes = 0;


                    if (department.VacantLeadUserId.HasValue)
                    {
                        var vacantLeadId = department.VacantLeadUserId.Value;

                        // Tính quota trước khi chuyển
                        var vacantAllocations = await _quotaAllocationService.GetOrderedAsync(
                            QuotaOwnerKind.User, vacantLeadId, ct);
                        quotaToNewLeadBytes = vacantAllocations?.Sum(a => a.GrantedBytes) ?? 0L;

                        // Chuyển file cá nhân TP cũ (tạm giữ) vào drive TP mới, đánh dấu pending handover
                        var vacantUser = await _context.Users
                            .FirstOrDefaultAsync(u => u.Id == vacantLeadId && u.TenantId == request.TenantId, ct);
                        var vacantFullName = vacantUser?.FullName ?? "Trưởng phòng cũ";

                        var transferResult = await _dataHandoverEngine.TransferUserAssetsAsync(
                            new TransferAssetsRequest(
                                TenantId: request.TenantId,
                                SourceUserId: vacantLeadId,
                                SourceUserFullName: vacantFullName,
                                DestinationDriveKind: DriveKind.Personal,
                                DestinationDriveOwnerId: newAdmin.Id,
                                OwningDepartmentId: department.Id,
                                MarkPendingHandover: true),
                            ct,
                            autoSaveChanges: false);

                        vacantLeadHandoverFolderId = transferResult.HandoverFolderId;
                        rootFolderIdsToMove = transferResult.RootFoldersToMove.Select(f => f.Id).ToList();
                        looseFileIdsToMove = transferResult.LooseFilesToMove.Select(f => f.Id).ToList();
                        transferredFilesCount += transferResult.TransferredFilesCount;
                        transferredBytes += transferResult.TransferredBytes;

                        // Chuyển quota từ TP cũ sang TP mới
                        await _quotaAllocationService.TransferOwnerAsync(
                            QuotaOwnerKind.User, vacantLeadId,
                            QuotaOwnerKind.User, newAdmin.Id,
                            ct);

                        department.VacantLeadUserId = null;

                        capturedHasVacantLead = true;
                        capturedVacantLeadId = vacantLeadId;
                    }

                    // =========================================================================
                    // CHUYỂN GIAO KHO TÀI LIỆU TẠM GIỮ — NHÁNH LEGACY InterimHandoverFolderId (EARS-04a)
                    // =========================================================================
                    Guid? effectiveHandoverFolderId = request.HandoverFolderId ?? department.InterimHandoverFolderId;


                    Folder? handoverFolder = null;

                    if (effectiveHandoverFolderId.HasValue)
                    {
                        handoverFolder = await _context.Folders
                            .FirstOrDefaultAsync(f => f.Id == effectiveHandoverFolderId.Value && f.TenantId == request.TenantId, ct);

                        // OWASP A01 (Broken Object Level Authorization): Kiểm tra phân quyền thư mục bàn giao
                        var isAuthorizedFolder = handoverFolder != null &&
                            (handoverFolder.Id == department.InterimHandoverFolderId ||
                             (_currentUserService.UserId.HasValue && handoverFolder.OwnerId == _currentUserService.UserId.Value));

                        if (!isAuthorizedFolder)
                        {
                            await transaction.RollbackAsync(ct);
                            errorMessage = "Thư mục bàn giao tạm giữ không hợp lệ hoặc không thuộc quyền sở hữu của Quản trị viên Tổ chức.";
                            return;
                        }

                        // Nếu folder chưa thuộc Kho chung, chuyển về thư mục gốc cá nhân của Lead mới
                        if (handoverFolder!.DriveKind != DriveKind.DepartmentShared)
                        {
                            handoverFolder.OwnerId = newAdmin.Id;
                            handoverFolder.ParentFolderId = null;
                        }
                        handoverFolder.DepartmentId = department.Id;
                        handoverFolder.UpdatedAt = DateTime.UtcNow;

                        // Thu thập tất cả folder con
                        var allFolderIds = new HashSet<Guid> { handoverFolder.Id };
                        var currentLevelParentIds = new List<Guid> { handoverFolder.Id };

                        while (currentLevelParentIds.Count > 0)
                        {
                            var children = await _context.Folders
                                .Where(f => f.ParentFolderId.HasValue && currentLevelParentIds.Contains(f.ParentFolderId.Value) && f.TenantId == request.TenantId)
                                .ToListAsync(ct);

                            if (children.Count == 0) break;

                            currentLevelParentIds.Clear();
                            foreach (var child in children)
                            {
                                if (allFolderIds.Add(child.Id))
                                {
                                    if (child.DriveKind != DriveKind.DepartmentShared)
                                    {
                                        child.OwnerId = newAdmin.Id;
                                    }
                                    child.DepartmentId = department.Id;
                                    child.UpdatedAt = DateTime.UtcNow;
                                    currentLevelParentIds.Add(child.Id);
                                }
                            }
                        }

                        // Chuyển toàn bộ files thuộc cây thư mục bàn giao
                        var filesToTransfer = await _context.FileEntries
                            .Where(f => f.FolderId.HasValue && allFolderIds.Contains(f.FolderId.Value) && !f.IsDeleted)
                            .ToListAsync(ct);

                        transferredFilesCount += filesToTransfer.Count;
                        transferredBytes += filesToTransfer.Sum(f => f.SizeBytes);

                        foreach (var file in filesToTransfer)
                        {
                            if (file.DriveKind != DriveKind.DepartmentShared)
                            {
                                file.OwnerId = newAdmin.Id;
                            }
                            file.OwningDepartmentId = department.Id;
                            file.UpdatedAt = DateTime.UtcNow;
                        }
                    }

                    // =========================================================================
                    // CẬP NHẬT PHÒNG BAN & RESET TRẠNG THÁI KHUYẾT LEAD
                    // =========================================================================
                    var newAdminQuota = _context.UserStorageQuotas.Local.FirstOrDefault(q => q.UserId == newAdmin.Id)
                        ?? await _context.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == newAdmin.Id, ct);

                    long finalAdminQuotaBytes = quotaToNewLeadBytes > 0 ? quotaToNewLeadBytes : (newAdminQuota?.QuotaBytes ?? 0L);

                    department.VacantLeadQuotaBytes = null;
                    department.InterimHandoverFolderId = null;
                    department.UpdatedAt = DateTime.UtcNow;

                    // Ghi AuditLog
                    var auditLog = new AuditLog
                    {
                        Id = Guid.NewGuid(),
                        TenantId = request.TenantId,
                        UserId = _currentUserService.UserId,
                        Action = "ASSIGN_VACANT_DEPARTMENT_LEAD",
                        EntityName = "Department",
                        EntityId = department.Id,
                        Details = $"Bổ nhiệm Trưởng phòng '{newAdmin.FullName}' ({newAdmin.Email}) cho phòng ban '{department.Name}'. Hình thức: {(isInternalPromotion ? "Thăng chức nội bộ" : "Mời qua Email")}. Bàn giao {transferredFilesCount} files ({transferredBytes} bytes). InterimHold: {capturedHasVacantLead}.",
                        CreatedAt = DateTime.UtcNow
                    };
                    await _context.AuditLogs.AddAsync(auditLog, ct);

                    // Enqueue identity provisioning for the new admin
                    // For external invite: already enqueued by IInvitationIssuer above; for internal promo: enqueue directly.
                    if (isInternalPromotion)
                        await _identitySync.EnqueueProvisionAsync(newAdmin, ct);
                    await _context.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);

                    // Capture for post-commit
                    capturedNewAdminId = newAdmin.Id;
                    capturedHandoverFolderId = vacantLeadHandoverFolderId;
                    capturedRootFolderIds = rootFolderIdsToMove;
                    capturedLooseFileIds = looseFileIdsToMove;
                    capturedIsInternalPromotion = isInternalPromotion;

                    resultDto = new AssignVacantDepartmentLeadResultDto
                    {
                        DepartmentId = department.Id,
                        DepartmentName = department.Name,
                        NewDepartmentAdminId = newAdmin.Id,
                        NewDepartmentAdminName = newAdmin.FullName,
                        NewDepartmentAdminEmail = newAdmin.Email,
                        IsInternalPromotion = isInternalPromotion,
                        IsInvitationEmailSent = !isInternalPromotion && !string.IsNullOrEmpty(invitationTokenString),
                        TransferredFolderId = handoverFolder?.Id,
                        TransferredFilesCount = transferredFilesCount,
                        TransferredBytes = transferredBytes,
                        NewAdminTotalQuotaBytes = finalAdminQuotaBytes,
                        QuotaToNewLeadBytes = quotaToNewLeadBytes,
                        AssignedAt = DateTime.UtcNow
                    };
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync(ct);
                    _logger.LogError(ex, "Lỗi xảy ra trong quá trình Bổ nhiệm Trưởng phòng cho phòng ban khuyết: {DepartmentId}", request.DepartmentId);
                    throw;
                }
            });
        }
        catch (Exception ex) when (resultDto == null)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong quá trình Bổ nhiệm Trưởng phòng: {DepartmentId}", request.DepartmentId);
            return Result<AssignVacantDepartmentLeadResultDto>.Failure($"Đã xảy ra lỗi trong quá trình xử lý: {ex.Message}");
        }

        if (resultDto == null)
        {
            return Result<AssignVacantDepartmentLeadResultDto>.Failure(
                errorMessage ?? "Dữ liệu không hợp lệ hoặc không đủ quyền thực hiện.");
        }

        if (cancelledRequests.Count > 0)
        {
            await PendingQuotaCancelNotifier.NotifyAsync(
                _context, _quotaNotifier, cancelledRequests, PendingQuotaCancelReasons.RoleChanged, CancellationToken.None);
        }

        // Đồng bộ Scope phòng ban lên Redis
        if (_coordinator != null)
        {
            var deptScopeKey = $"department:{request.DepartmentId}";
            var deptHashKey = ComputeHash256($"assign-lead:{capturedNewAdminId:N}:{request.DepartmentId:N}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(deptScopeKey, deptHashKey, deptHashKey),
                _currentUserService.UserId ?? Guid.Empty,
                _ => Task.CompletedTask,
                CancellationToken.None);
        }

        // =========================================================================
        // POST-COMMIT: ProvisionAsync (idempotent) cho cả hai hình thức
        // =========================================================================
        try
        {
            await _folderProvisioning.ProvisionAsync(capturedNewAdminId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ProvisionAsync failed for new lead {UserId}", capturedNewAdminId);
        }

        // POST-COMMIT: Physical relocation cho tài sản InterimHold
        if (capturedHasVacantLead)
        {
            try
            {
                await _physicalRelocator.RelocateAsync(new HandoverRelocationRequest(
                    TenantId: request.TenantId,
                    DepartmentId: request.DepartmentId,
                    OldAdminId: capturedVacantLeadId,
                    NewAdminId: capturedNewAdminId,
                    HandoverFolderId: capturedHandoverFolderId,
                    RootFolderIdsToMove: capturedRootFolderIds,
                    LooseFileIdsToMove: capturedLooseFileIds,
                    SharedFileIds: Array.Empty<Guid>(),
                    DeleteOldAdminRoot: true
                ), CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "RelocateAsync failed for vacantLead {AdminId}", capturedVacantLeadId);
            }
        }

        // =========================================================================
        // POST-COMMIT: GỬI GMAIL MỜI KÍCH HOẠT NGOÀI TRANSACTION
        // =========================================================================
        if (!capturedIsInternalPromotion && !string.IsNullOrEmpty(invitationTokenString))
        {
            try
            {
                var dept = await _context.Departments.FirstOrDefaultAsync(d => d.Id == request.DepartmentId, CancellationToken.None);
                var tenant = await _context.Tenants.FirstOrDefaultAsync(t => t.Id == request.TenantId, CancellationToken.None);
                await _emailService.SendDepartmentAdminInvitationAsync(
                    toEmail: resultDto.NewDepartmentAdminEmail,
                    recipientName: resultDto.NewDepartmentAdminName,
                    tenantName: tenant?.Name ?? "Tổ chức",
                    departmentName: dept?.Name ?? resultDto.DepartmentName,
                    token: invitationTokenString,
                    cancellationToken: CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gửi email kích hoạt tới '{MaskedEmail}'. Token vẫn an toàn trong CSDL.", MaskEmail(resultDto.NewDepartmentAdminEmail));
            }
        }

        return Result<AssignVacantDepartmentLeadResultDto>.Success(resultDto);
    }

    /// <summary>
    /// Mask PII email để ngăn chặn rò rỉ dữ liệu nhạy cảm ra hệ thống giám sát tập trung (Zero Secret/PII Policy)
    /// </summary>
    private static string MaskEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) return "***";
        var parts = email.Split('@');
        var name = parts[0];
        var maskedName = name.Length <= 2 ? name[0] + "***" : name[..2] + "***" + name[^1];
        return $"{maskedName}@{parts[1]}";
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
