using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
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

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;

/// <summary>
/// Handler xử lý quy trình vô hiệu hóa Trưởng phòng và bàn giao tài sản số:
/// file chia sẻ → Kho chung, file cá nhân → drive TP mới.
/// </summary>
public class OffboardDepartmentAdminCommandHandler : IRequestHandler<OffboardDepartmentAdminCommand, Result<OffboardDepartmentAdminResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IDataHandoverEngine _dataHandoverEngine;
    private readonly IHandoverPhysicalRelocator _physicalRelocator;
    private readonly IAccountFolderProvisioningService _folderProvisioning;
    private readonly IPendingQuotaRequestCanceller _pendingCanceller;
    private readonly IQuotaNotificationService _quotaNotifier;
    private readonly IDepartmentSharedLinkMaterializer _materializer;
    private readonly ILogger<OffboardDepartmentAdminCommandHandler> _logger;
    private readonly IIdentitySync _identitySync;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public OffboardDepartmentAdminCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IQuotaAllocationService quotaAllocationService,
        IDataHandoverEngine dataHandoverEngine,
        IHandoverPhysicalRelocator physicalRelocator,
        IAccountFolderProvisioningService folderProvisioning,
        IPendingQuotaRequestCanceller pendingCanceller,
        IQuotaNotificationService quotaNotifier,
        ILogger<OffboardDepartmentAdminCommandHandler> logger,
        IDepartmentSharedLinkMaterializer? materializer = null,
        IIdentitySync? identitySync = null,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _emailService = emailService;
        _quotaAllocationService = quotaAllocationService;
        _dataHandoverEngine = dataHandoverEngine;
        _physicalRelocator = physicalRelocator;
        _folderProvisioning = folderProvisioning;
        _pendingCanceller = pendingCanceller;
        _quotaNotifier = quotaNotifier;
        _materializer = materializer ?? NullDepartmentSharedLinkMaterializer.Instance;
        _logger = logger;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _invitationIssuer = invitationIssuer ?? new NoOpInvitationIssuer();
        _coordinator = coordinator;
    }

    private enum HandoverScenario
    {
        InviteNewDepartmentLead,
        InterimTenantAdmin,
        DesignatedEmployee
    }

    public async Task<Result<OffboardDepartmentAdminResultDto>> Handle(
        OffboardDepartmentAdminCommand request,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(100));
        var ct = deadline.Token;

        if (_currentUserService.TenantId.HasValue && _currentUserService.TenantId.Value != request.TenantId)
        {
            return Result<OffboardDepartmentAdminResultDto>.Failure("Không có quyền thao tác trên tổ chức khác.");
        }

        if (request.TargetUserId.HasValue && request.DepartmentAdminId == request.TargetUserId.Value)
        {
            return Result<OffboardDepartmentAdminResultDto>.Failure("Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc.");
        }

        bool hasTargetUser = request.TargetUserId.HasValue && request.TargetUserId.Value != Guid.Empty;
        bool hasNewAdminEmail = !string.IsNullOrWhiteSpace(request.NewAdminEmail);

        if (request.Scenario.HasValue)
        {
            // Mời trưởng phòng mới 
            if (request.Scenario.Value == DepartmentAdminOffboardScenario.InviteNewLead && !hasNewAdminEmail)
            {
                return Result<OffboardDepartmentAdminResultDto>.Failure("Vui lòng nhập Email mời Trưởng phòng mới.");
            }
            // Chỉ định nhân viên để thăng chức
            if (request.Scenario.Value == DepartmentAdminOffboardScenario.DesignatedEmployee && !hasTargetUser)
            {
                return Result<OffboardDepartmentAdminResultDto>.Failure("Vui lòng chỉ định nhân viên trong phòng ban để thăng chức.");
            }
        }
        else
        {
            if (!hasTargetUser && !hasNewAdminEmail)
            {
                return Result<OffboardDepartmentAdminResultDto>.Failure("Vui lòng chỉ định người tiếp nhận bàn giao hoặc nhập Email mời Trưởng phòng mới.");
            }

            if (hasTargetUser && hasNewAdminEmail)
            {
                return Result<OffboardDepartmentAdminResultDto>.Failure("Vui lòng chọn duy nhất một hình thức: Chỉ định người tiếp nhận có sẵn hoặc Mời Trưởng phòng mới qua Email.");
            }
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        OffboardDepartmentAdminResultDto? resultDto = null;
        string? invitationTokenString = null;
        User? targetUserForEmail = null;
        // Danh sách quota đang chờ duyệt của trưởng phòng cũ
        IReadOnlyList<QuotaRequest> cancelledOldAdminRequests = Array.Empty<QuotaRequest>();
        // Danh sách quota chờ duyệt của trưởng phòng mới 
        IReadOnlyList<QuotaRequest> cancelledTargetRequests = Array.Empty<QuotaRequest>();
        Guid? deptIdForEmail = null;
        string? errorMessage = null;

        // Variables captured for post-commit work
        HandoverScenario capturedScenario = HandoverScenario.InterimTenantAdmin;
        Guid capturedDeptId = Guid.Empty;
        Guid capturedOldAdminId = Guid.Empty;
        User? capturedOldAdmin = null;
        Guid? capturedNewAdminId = null;
        //ID thư mục bàn giao
        Guid? capturedHandoverFolderId = null;
        //Danh sách ID các thư mục cao nhất
        IReadOnlyList<Guid> capturedRootFolderIds = Array.Empty<Guid>();
        //Danh sách các file lẻ
        IReadOnlyList<Guid> capturedLooseFileIds = Array.Empty<Guid>();
        //Danh sách các file 
        IReadOnlyList<Guid> capturedSharedFileIds = Array.Empty<Guid>();

        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                try
                {
                    // =========================================================================
                    // BƯỚC 1: XÁC THỰC NGƯỜI NGHỈ VIỆC
                    // =========================================================================
                    var oldAdmin = await _context.Users
                        .Include(u => u.UserRoles)
                            .ThenInclude(ur => ur.Role)
                        .Include(u => u.Department)
                        .FirstOrDefaultAsync(u => u.Id == request.DepartmentAdminId && u.TenantId == request.TenantId, ct);

                    if (oldAdmin == null)
                    {
                        errorMessage = "Tài khoản Trưởng phòng cần vô hiệu hóa không tồn tại hoặc đã bị khóa trước đó.";
                        await transaction.RollbackAsync(ct);
                        return;
                    }
                    if (!oldAdmin.IsActive)
                    {
                        errorMessage = "Tài khoản Trưởng phòng cần vô hiệu hóa không tồn tại hoặc đã bị khóa trước đó.";
                        await transaction.RollbackAsync(ct);
                        return;
                    }

                    var isDeptAdmin = oldAdmin.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");
                    if (!isDeptAdmin)
                    {
                        await transaction.RollbackAsync(ct);
                        resultDto = null;
                        return;
                    }

                    var deptId = oldAdmin.DepartmentId;
                    if (!deptId.HasValue)
                    {
                        var deptOfAdmin = await _context.Departments
                            .FirstOrDefaultAsync(d => d.TenantId == request.TenantId && d.Users.Any(u => u.Id == oldAdmin.Id), ct);
                        deptId = deptOfAdmin?.Id;
                    }

                    if (!deptId.HasValue)
                    {
                        await transaction.RollbackAsync(ct);
                        resultDto = null;
                        return;
                    }

                    deptIdForEmail = deptId;

                    // =========================================================================
                    // BƯỚC 2: XÁC ĐỊNH NGƯỜI TIẾP NHẬN & KỊCH BẢN
                    // =========================================================================
                    User? targetUser = null;
                    HandoverScenario scenario;
                    string? tokenString = null;

                    if (request.Scenario == DepartmentAdminOffboardScenario.InterimHold)
                    {
                        scenario = HandoverScenario.InterimTenantAdmin;
                        // Người dung được chỉ định
                        if (hasTargetUser)
                        {
                            targetUser = await _context.Users
                                .Include(u => u.UserRoles)
                                    .ThenInclude(ur => ur.Role)
                                .FirstOrDefaultAsync(u => u.Id == request.TargetUserId!.Value && u.TenantId == request.TenantId, ct);
                        }
                        // Người đang thao tác (tenant)
                        else if (_currentUserService.UserId.HasValue)
                        {
                            targetUser = await _context.Users
                                .Include(u => u.UserRoles)
                                    .ThenInclude(ur => ur.Role)
                                .FirstOrDefaultAsync(u => u.Id == _currentUserService.UserId.Value && u.TenantId == request.TenantId, ct);
                        }
                    }
                    else if (request.Scenario == DepartmentAdminOffboardScenario.InviteNewLead || (!request.Scenario.HasValue && hasNewAdminEmail))
                    {
                        scenario = HandoverScenario.InviteNewDepartmentLead;
                        var normalizedEmail = request.NewAdminEmail!.Trim().ToLowerInvariant();

                        var existingUser = await _context.Users
                            .Include(u => u.UserRoles)
                            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, ct);

                        if (existingUser != null && existingUser.IsActive)
                        {
                            await transaction.RollbackAsync(ct);
                            resultDto = null;
                            return;
                        }

                        var deptAdminRole = await _context.Roles.FirstOrDefaultAsync(r => r.Name == "DepartmentAdmin", ct);
                        if (deptAdminRole == null)
                        {
                            await transaction.RollbackAsync(ct);
                            resultDto = null;
                            return;
                        }

                        // All accounts go through invitation-first flow (spec §2: no self-registration).
                        // IsActive=true so Auth can process acceptance; Ready=false in Auth prevents login until accepted.
                        if (existingUser != null)
                        {
                            // Tái sử dụng danh tính (Reactivation): Giữ nguyên UserId cũ để đồng bộ 1-1 với Auth Service
                            targetUser = existingUser;
                            targetUser.FirstName = request.NewAdminFirstName!.Trim();
                            targetUser.LastName = request.NewAdminLastName!.Trim();
                            targetUser.PhoneNumber = string.IsNullOrWhiteSpace(request.NewAdminPhoneNumber) ? null : request.NewAdminPhoneNumber.Trim();
                            targetUser.TenantId = request.TenantId;
                            targetUser.DepartmentId = deptId;
                            targetUser.IsActive = true;
                            targetUser.EmailConfirmed = false;
                            targetUser.CreatedByUserId = _currentUserService.UserId;
                            targetUser.AuthorizationVersion = checked(targetUser.AuthorizationVersion + 1);
                            targetUser.UpdatedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            targetUser = new User
                            {
                                Id = Guid.NewGuid(),
                                Email = request.NewAdminEmail!.Trim(),
                                FirstName = request.NewAdminFirstName!.Trim(),
                                LastName = request.NewAdminLastName!.Trim(),
                                PhoneNumber = string.IsNullOrWhiteSpace(request.NewAdminPhoneNumber) ? null : request.NewAdminPhoneNumber.Trim(),
                                TenantId = request.TenantId,
                                DepartmentId = deptId,
                                IsActive = true,
                                EmailConfirmed = false,
                                CreatedByUserId = _currentUserService.UserId
                            };

                            await _context.Users.AddAsync(targetUser, ct);
                        }

                        var hasDeptAdminRole = targetUser.UserRoles.Any(ur => ur.RoleId == deptAdminRole.Id);
                        if (!hasDeptAdminRole)
                        {
                            var newUserRole = new UserRole
                            {
                                Id = Guid.NewGuid(),
                                UserId = targetUser.Id,
                                RoleId = deptAdminRole.Id,
                                User = targetUser,
                                Role = deptAdminRole
                            };
                            targetUser.UserRoles.Add(newUserRole);
                            _context.UserRoles.Add(newUserRole);
                        }

                        tokenString = await _invitationIssuer.IssueAsync(targetUser, "DepartmentAdminInvitation", TimeSpan.FromHours(48), ct);
                    }
                    else
                    {
                        var existingTargetUser = await _context.Users
                            .Include(u => u.UserRoles)
                                .ThenInclude(ur => ur.Role)
                            .Include(u => u.Department)
                            .FirstOrDefaultAsync(u => u.Id == request.TargetUserId!.Value && u.TenantId == request.TenantId, ct);

                        if (existingTargetUser == null || !existingTargetUser.IsActive)
                        {
                            await transaction.RollbackAsync(ct);
                            resultDto = null;
                            return;
                        }

                        targetUser = existingTargetUser;
                        var isTenantAdmin = targetUser.UserRoles.Any(ur =>
                            ur.Role != null && (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "Admin"));

                        if (request.Scenario == DepartmentAdminOffboardScenario.DesignatedEmployee)
                        {
                            scenario = HandoverScenario.DesignatedEmployee;
                            if (deptId.HasValue && targetUser.DepartmentId != deptId.Value)
                            {
                                errorMessage = "Nhân sự được chỉ định nhận bàn giao phải thuộc cùng phòng ban với Trưởng phòng đang nghỉ việc.";
                                await transaction.RollbackAsync(ct);
                                return;
                            }
                        }
                        else
                        {
                            if (isTenantAdmin)
                            {
                                scenario = HandoverScenario.InterimTenantAdmin;
                            }
                            else
                            {
                                scenario = HandoverScenario.DesignatedEmployee;
                                if (deptId.HasValue && targetUser.DepartmentId != deptId.Value)
                                {
                                    errorMessage = "Nhân sự được chỉ định nhận bàn giao phải thuộc cùng phòng ban với Trưởng phòng đang nghỉ việc.";
                                    await transaction.RollbackAsync(ct);
                                    return;
                                }
                            }
                        }
                    }

                    // =========================================================================
                    // BƯỚC 3: ZERO-DAY ACCESS REVOCATION
                    // =========================================================================
                    var revokeResult = await _dataHandoverEngine.RevokeUserAccessAsync(oldAdmin.Id, ct, autoSaveChanges: false);
                    int abortedUploadSessionsCount = revokeResult.AbortedUploadSessionsCount;

                    oldAdmin.DepartmentId = null;

                    //Hủy các yêu cầu xin thêm dung lượng
                    cancelledOldAdminRequests = await _pendingCanceller.CancelPendingForRequesterAsync(
                        oldAdmin.Id, PendingQuotaCancelReasons.AccountLocked, _currentUserService.UserId, ct);

                    var oldDeptAdminRole = oldAdmin.UserRoles
                        .FirstOrDefault(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");
                    if (oldDeptAdminRole != null)
                    {
                        _context.UserRoles.Remove(oldDeptAdminRole);
                    }

                    // =========================================================================
                    // BƯỚC 3b: CHUYỂN THẬT TỆP LIÊN KẾT VÀO KHO CHUNG (Task 5)
                    // =========================================================================
                    var materializeResult = await _materializer.MaterializeAsync(oldAdmin.Id, ct);

                    // =========================================================================
                    // BƯỚC 4: CHUYỂN FILE ĐÃ CHIA SẺ VÀO KHO CHUNG
                    // =========================================================================
                    var sharedResult = await _dataHandoverEngine.TransferSharedFilesToDepartmentAsync(
                        request.TenantId,
                        oldAdmin.Id,
                        oldAdmin.FullName,
                        deptId.Value,
                        ct,
                        autoSaveChanges: false);

                    // =========================================================================
                    // BƯỚC 5: CHUYỂN QUOTA FILE CHIA SẺ VỀ KHO CHUNG
                    // =========================================================================
                    // Include materialized link bytes (quota already moved inside MaterializeAsync)
                    long quotaToSharedBytes = materializeResult.Bytes;
                    if (sharedResult.FileIds.Count > 0)
                    {
                        quotaToSharedBytes += await _quotaAllocationService.MoveFileQuotaAsync(
                            QuotaOwnerKind.User, oldAdmin.Id,
                            QuotaOwnerKind.DepartmentShared, deptId.Value,
                            sharedResult.FileIds,
                            ct);
                    }

                    // =========================================================================
                    // BƯỚC 6: ĐIỀU PHỐI KỊCH BẢN
                    // =========================================================================
                    bool isNewLeadAssigned = false;
                    // Id thư mục bàn giao
                    Guid? handoverFolderId = null;
                    string? handoverFolderName = null;
                    int transferredFilesCount = 0;
                    long transferredBytes = 0;
                    int transferredFoldersCount = 0;
                    long quotaToNewLeadBytes = 0;
                    IReadOnlyList<Guid> rootFolderIdsToMove = Array.Empty<Guid>();
                    IReadOnlyList<Guid> looseFileIdsToMove = Array.Empty<Guid>();

                    switch (scenario)
                    {
                        case HandoverScenario.DesignatedEmployee:
                        case HandoverScenario.InviteNewDepartmentLead:
                            {
                                // Tính QuotaToNewLeadBytes = tổng Granted của TP cũ ngay trước TransferOwnerAsync
                                var oldAdminAllocations = await _quotaAllocationService.GetOrderedAsync(
                                    QuotaOwnerKind.User, oldAdmin.Id, ct);
                                quotaToNewLeadBytes = oldAdminAllocations?.Sum(a => a.GrantedBytes) ?? 0L;

                                // Bàn giao file cá nhân vào drive TP mới (hoặc tạm vào shared nếu InviteNewLead và targetUser mới)
                                var destOwnerId = targetUser?.Id ?? Guid.NewGuid(); // fallback không xảy ra
                                var transferResult = await _dataHandoverEngine.TransferUserAssetsAsync(new TransferAssetsRequest(
                                    TenantId: request.TenantId,
                                    SourceUserId: oldAdmin.Id,
                                    SourceUserFullName: oldAdmin.FullName,
                                    DestinationDriveKind: DriveKind.Personal,
                                    DestinationDriveOwnerId: destOwnerId,
                                    OwningDepartmentId: deptId.Value,
                                    MarkPendingHandover: true
                                ), ct, autoSaveChanges: false);

                                handoverFolderId = transferResult.HandoverFolderId;
                                handoverFolderName = transferResult.HandoverFolderName;
                                transferredFilesCount = transferResult.TransferredFilesCount;
                                transferredBytes = transferResult.TransferredBytes;
                                transferredFoldersCount = transferResult.TransferredFoldersCount;
                                rootFolderIdsToMove = transferResult.RootFoldersToMove.Select(f => f.Id).ToList();
                                looseFileIdsToMove = transferResult.LooseFilesToMove.Select(f => f.Id).ToList();

                                // Chuyển quota cá nhân từ TP cũ sang TP mới
                                if (targetUser != null)
                                {
                                    await _quotaAllocationService.TransferOwnerAsync(
                                        QuotaOwnerKind.User, oldAdmin.Id,
                                        QuotaOwnerKind.User, targetUser.Id,
                                        ct);
                                }

                                // Xử lý khi mời nhân viên mới 
                                if (scenario == HandoverScenario.DesignatedEmployee && targetUser != null)
                                {
                                    await PromoteToDepartmentLeadAsync(targetUser, deptId, ct);
                                    cancelledTargetRequests = await _pendingCanceller.CancelPendingForRequesterAsync(
                                        targetUser.Id, PendingQuotaCancelReasons.RoleChanged, _currentUserService.UserId, ct);
                                }

                                isNewLeadAssigned = true;
                                break;
                            }

                        case HandoverScenario.InterimTenantAdmin:
                            {
                                // File cá nhân giữ nguyên; chỉ ghi nhận trạng thái khuyết Lead
                                var deptEntity = await _context.Departments
                                    .FirstOrDefaultAsync(d => d.Id == deptId.Value && d.TenantId == request.TenantId, ct);
                                if (deptEntity != null)
                                {
                                    deptEntity.VacantLeadUserId = oldAdmin.Id;
                                    var oldAdminAllocations = await _quotaAllocationService.GetOrderedAsync(
                                        QuotaOwnerKind.User, oldAdmin.Id, ct);
                                    long totalGranted = oldAdminAllocations?.Sum(a => a.GrantedBytes) ?? 0L;
                                    long totalUsed = oldAdminAllocations?.Sum(a => a.UsedBytes) ?? 0L;

                                    // Bảo lưu trọn vẹn toàn bộ hạn mức định mức của vị trí Trưởng phòng (totalGranted, ví dụ 10 GB)
                                    // làm ngân sách tạm giữ khuyết Lead (VacantLeadQuotaBytes).
                                    // Khi bổ nhiệm Trưởng phòng mới (AssignVacantDepartmentLead), toàn bộ hạn mức này
                                    // sẽ tự động chuyển sang cho Trưởng phòng mới sử dụng ngay mà không cần cấp tay.
                                    deptEntity.VacantLeadQuotaBytes = totalGranted;
                                    deptEntity.UpdatedAt = DateTime.UtcNow;

                                    // Đồng bộ trên UserStorageQuota để phản ánh đúng hạn mức đang tạm giữ cho vị trí Lead khuyết,
                                    // đảm bảo thỏa mãn ràng buộc CK_UserStorageQuotas_UsedBytes_Lte_QuotaBytes (Used <= Quota).
                                    var oldAdminQuota = await _context.UserStorageQuotas
                                        .FirstOrDefaultAsync(q => q.UserId == oldAdmin.Id, ct);
                                    if (oldAdminQuota != null)
                                    {
                                        oldAdminQuota.QuotaBytes = totalGranted;
                                        oldAdminQuota.UsedBytes = totalUsed;
                                        oldAdminQuota.UpdatedAt = DateTime.UtcNow;
                                    }
                                }
                                isNewLeadAssigned = false;
                                break;
                            }
                    }

                    invitationTokenString = tokenString;
                    // Cần cho bước gửi gmail
                    targetUserForEmail = scenario == HandoverScenario.InviteNewDepartmentLead ? targetUser : null;

                    // =========================================================================
                    // BƯỚC 7: AUDIT LOG
                    // =========================================================================
                    var auditLog = new AuditLog
                    {
                        Id = Guid.NewGuid(),
                        TenantId = request.TenantId,
                        UserId = _currentUserService.UserId,
                        Action = "OFFBOARD_DEPARTMENT_ADMIN",
                        EntityName = "User",
                        EntityId = oldAdmin.Id,
                        Details = $"Vô hiệu hóa Trưởng phòng '{oldAdmin.FullName}' ({oldAdmin.Email}). Kịch bản: {scenario}. " +
                                  $"File chia sẻ → Kho chung: {sharedResult.FileIds.Count} files ({sharedResult.TransferredBytes} bytes). " +
                                  $"File cá nhân → Drive TP mới: {transferredFilesCount} files ({transferredBytes} bytes). " +
                                  $"Bổ nhiệm Lead mới: {isNewLeadAssigned}. Lý do: {request.HandoverReason ?? "N/A"}",
                        CreatedAt = DateTime.UtcNow
                    };
                    _context.AuditLogs.Add(auditLog);

                    // Set deactivation flag; outbox is written via coordinator after the transaction commits
                    // (spec §7.2: block Redis first, then write outbox).
                    oldAdmin.IsActive = false;
                    await _context.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);

                    // Capture for post-commit (including coordinator call)
                    capturedScenario = scenario;
                    capturedDeptId = deptId.Value;
                    capturedOldAdminId = oldAdmin.Id;
                    capturedOldAdmin = oldAdmin;
                    capturedNewAdminId = targetUser?.Id;
                    capturedHandoverFolderId = handoverFolderId;
                    capturedRootFolderIds = rootFolderIdsToMove;
                    capturedLooseFileIds = looseFileIdsToMove;
                    capturedSharedFileIds = materializeResult.FileIds.Count > 0
                        ? (IReadOnlyList<Guid>)materializeResult.FileIds.Concat(sharedResult.FileIds).ToList()
                        : sharedResult.FileIds;

                    resultDto = new OffboardDepartmentAdminResultDto(
                        OffboardedUserId: oldAdmin.Id,
                        TargetUserId: targetUser?.Id,
                        HandoverFolderId: handoverFolderId,
                        HandoverFolderName: handoverFolderName,
                        TransferredFilesCount: transferredFilesCount,
                        TransferredBytes: transferredBytes,
                        TransferredFoldersCount: transferredFoldersCount,
                        SharedFolderId: sharedResult.ContainerFolderId,
                        SharedFilesCount: sharedResult.FileIds.Count,
                        SharedBytes: sharedResult.TransferredBytes,
                        QuotaToNewLeadBytes: quotaToNewLeadBytes,
                        QuotaToSharedBytes: quotaToSharedBytes,
                        AbortedUploadSessionsCount: abortedUploadSessionsCount,
                        IsNewDepartmentLeadAssigned: isNewLeadAssigned,
                        OffboardedAt: DateTime.UtcNow
                    );
                }
                catch (BusinessRuleException)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
            });
        }
        catch (BusinessRuleException ex)
        {
            _logger.LogWarning(ex, "BusinessRule violation during offboard {AdminId}", request.DepartmentAdminId);
            return Result<OffboardDepartmentAdminResultDto>.Failure(ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong quá trình Offboard Trưởng phòng: {AdminId}", request.DepartmentAdminId);
            return Result<OffboardDepartmentAdminResultDto>.Failure("Đã xảy ra lỗi, vui lòng thử lại.");
        }

        if (resultDto == null)
        {
            return Result<OffboardDepartmentAdminResultDto>.Failure(
                errorMessage ?? "Dữ liệu không hợp lệ hoặc không đủ quyền thực hiện.");
        }

        // Spec §7.2: block Redis first (via coordinator), then sync Auth via outbox.
        // The capturedOldAdmin entity has IsActive=false and AuthorizationVersion already bumped from the transaction above.
        if (capturedOldAdmin != null)
        {
            var adminScopeKey = capturedOldAdmin.TenantId.HasValue ? $"tenant:{capturedOldAdmin.TenantId}" : "global";
            var adminHashKey = ComputeHash256($"admin-offboard:{capturedOldAdmin.Id:N}:{capturedOldAdmin.AuthorizationVersion}");
            if (_coordinator != null)
            {
                await _coordinator.ExecuteAsync(
                    new MutationRequest(adminScopeKey, adminHashKey, adminHashKey),
                    _currentUserService.UserId ?? Guid.Empty,
                    async oCt => { await _identitySync.EnqueueProvisionAsync(capturedOldAdmin, oCt); },
                    ct);
            }
            else
            {
                await _identitySync.EnqueueProvisionAsync(capturedOldAdmin, ct);
                await _context.SaveChangesAsync(ct);
            }
        }

        // Đồng bộ Scope phòng ban lên Redis (đặc biệt khi có Trưởng phòng mới được bổ nhiệm / mời qua email)
        if (_coordinator != null && capturedDeptId != Guid.Empty)
        {
            var deptScopeKey = $"department:{capturedDeptId}";
            var deptHashKey = ComputeHash256($"dept-handover:{capturedDeptId:N}:{capturedOldAdmin?.AuthorizationVersion ?? 0}:{capturedNewAdminId?.ToString("N") ?? ""}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(deptScopeKey, deptHashKey, deptHashKey),
                _currentUserService.UserId ?? Guid.Empty,
                _ => Task.CompletedTask,
                ct);
        }

        await PendingQuotaCancelNotifier.NotifyAsync(
            _context, _quotaNotifier, cancelledOldAdminRequests, PendingQuotaCancelReasons.AccountLocked, CancellationToken.None);
        await PendingQuotaCancelNotifier.NotifyAsync(
            _context, _quotaNotifier, cancelledTargetRequests, PendingQuotaCancelReasons.RoleChanged, CancellationToken.None);

        // Provision trước RelocateAsync cho kịch bản mời qua email
        if (capturedScenario == HandoverScenario.InviteNewDepartmentLead && capturedNewAdminId.HasValue)
        {
            try
            {
                //Khởi tạo foler mới cho người mới đến 
                await _folderProvisioning.ProvisionAsync(capturedNewAdminId.Value, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "ProvisionAsync failed for new lead {UserId}", capturedNewAdminId.Value);
            }
        }

        // Physical relocation (best-effort, ngoài transaction)
        try
        {
            // Chuyền file từ trưởng phòng cũ qua trưởng phòng mới trên drive
            // File nào share thì vào kho chung
            // Xóa folder của trưởng phòng cũ
            await _physicalRelocator.RelocateAsync(new HandoverRelocationRequest(
                TenantId: request.TenantId,
                DepartmentId: capturedDeptId,
                OldAdminId: capturedOldAdminId,
                NewAdminId: capturedNewAdminId,
                HandoverFolderId: capturedHandoverFolderId,
                RootFolderIdsToMove: capturedRootFolderIds,
                LooseFileIdsToMove: capturedLooseFileIds,
                SharedFileIds: capturedSharedFileIds,
                DeleteOldAdminRoot: capturedScenario != HandoverScenario.InterimTenantAdmin
            ), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RelocateAsync failed for offboard {AdminId}", capturedOldAdminId);
        }

        // Gửi email mời sau commit
        if (targetUserForEmail != null && !string.IsNullOrEmpty(invitationTokenString))
        {
            try
            {
                var tenant = await _context.Tenants.FirstOrDefaultAsync(t => t.Id == request.TenantId, CancellationToken.None);
                var department = deptIdForEmail.HasValue ? await _context.Departments.FirstOrDefaultAsync(d => d.Id == deptIdForEmail.Value, CancellationToken.None) : null;
                await _emailService.SendDepartmentAdminInvitationAsync(
                    toEmail: targetUserForEmail.Email,
                    recipientName: targetUserForEmail.FullName,
                    tenantName: tenant?.Name ?? "Tổ chức",
                    departmentName: department?.Name,
                    token: invitationTokenString,
                    cancellationToken: CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gửi email kích hoạt tới '{Email}'.", targetUserForEmail.Email);
            }
        }

        return Result<OffboardDepartmentAdminResultDto>.Success(resultDto);
    }

    private async Task PromoteToDepartmentLeadAsync(User targetUser, Guid? departmentId, CancellationToken ct)
    {
        var deptAdminRole = await _context.Roles.FirstOrDefaultAsync(r => r.Name == "DepartmentAdmin", ct);
        if (deptAdminRole == null)
            throw new InvalidOperationException("Vai trò 'DepartmentAdmin' chưa được định nghĩa trong hệ thống.");

        var oldRoles = await _context.UserRoles
            .Where(ur => ur.UserId == targetUser.Id && ur.RoleId != deptAdminRole.Id)
            .ToListAsync(ct);
        if (oldRoles.Count > 0)
            _context.UserRoles.RemoveRange(oldRoles);

        var oldRolesInNav = targetUser.UserRoles.Where(ur => ur.RoleId != deptAdminRole.Id).ToList();
        foreach (var r in oldRolesInNav)
            targetUser.UserRoles.Remove(r);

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

        if (departmentId.HasValue)
            targetUser.DepartmentId = departmentId.Value;

        targetUser.AuthorizationVersion = checked(targetUser.AuthorizationVersion + 1);
        targetUser.UpdatedAt = DateTime.UtcNow;

        // Session revocation is now handled by the Auth service (SSO port).
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
