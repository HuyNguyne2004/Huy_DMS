using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

/// <summary>
/// Handler xử lý quy trình vô hiệu hóa Nhân viên (Employee), thu hồi token tức thì,
/// chuyển giao tài sản số về Kho chung phòng ban (DepartmentShared) dưới dạng Bản chụp Chỉ đọc (Read-only Snapshot),
/// và thu hồi 100% Quota cá nhân hoàn trả về Quỹ phòng ban.
/// </summary>
public class OffboardEmployeeCommandHandler : IRequestHandler<OffboardEmployeeCommand, Result<OffboardEmployeeResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IPhysicalMoveService _physicalMoveService;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IDataHandoverEngine _dataHandoverEngine;
    private readonly IQuotaLockMonitor? _lockMonitor;
    private readonly IDepartmentAuthority? _departmentAuthority;
    private readonly IDepartmentSharedLinkMaterializer _materializer;
    private readonly ILogger<OffboardEmployeeCommandHandler> _logger;
    private readonly IIdentitySync _identitySync;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public OffboardEmployeeCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IQuotaAllocationService quotaAllocationService,
        IPhysicalMoveService physicalMoveService,
        IStorageServiceFactory storageServiceFactory,
        IDataHandoverEngine dataHandoverEngine,
        IDepartmentAuthority departmentAuthority,
        ILogger<OffboardEmployeeCommandHandler> logger)
        : this(context, currentUserService, emailService, quotaAllocationService, physicalMoveService, storageServiceFactory, dataHandoverEngine, null, departmentAuthority, logger, null, null, null) {}

    public OffboardEmployeeCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IQuotaAllocationService quotaAllocationService,
        IPhysicalMoveService physicalMoveService,
        IStorageServiceFactory storageServiceFactory,
        IDataHandoverEngine dataHandoverEngine,
        IQuotaLockMonitor? lockMonitor = null,
        IDepartmentAuthority? departmentAuthority = null,
        ILogger<OffboardEmployeeCommandHandler>? logger = null,
        IDepartmentSharedLinkMaterializer? materializer = null,
        IIdentitySync? identitySync = null,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _emailService = emailService;
        _quotaAllocationService = quotaAllocationService;
        _physicalMoveService = physicalMoveService;
        _storageServiceFactory = storageServiceFactory;
        _dataHandoverEngine = dataHandoverEngine;
        _lockMonitor = lockMonitor;
        _departmentAuthority = departmentAuthority;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _invitationIssuer = invitationIssuer ?? new NoOpInvitationIssuer();
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<OffboardEmployeeCommandHandler>.Instance;
        _materializer = materializer ?? NullDepartmentSharedLinkMaterializer.Instance;
        _coordinator = coordinator;
    }

    public async Task<Result<OffboardEmployeeResultDto>> Handle(OffboardEmployeeCommand request, CancellationToken ct)
    {
        // =========================================================================
        // PREFLIGHT 1: BẢO MẬT MULTI-TENANT & QUYỀN CALLER
        // =========================================================================
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Yêu cầu chưa được xác thực.");
        }

        var callerUserId = _currentUserService.UserId.Value;
        var callerTenantId = _currentUserService.TenantId;

        if (callerTenantId.HasValue && callerTenantId.Value != request.TenantId)
        {
            _logger.LogWarning("Security Alert: User {UserId} attempted cross-tenant offboard to Tenant {TenantId}", callerUserId, request.TenantId);
            return Result<OffboardEmployeeResultDto>.Failure("Không có quyền thao tác trên tổ chức khác.");
        }

        // =========================================================================
        // PREFLIGHT 2: TỐI ƯU EF CORE [ROUNDTRIP] - NẠP ĐỒNG THỜI CALLER, EMPLOYEE & TARGET
        // =========================================================================
        var userIdsToLoad = new HashSet<Guid> { callerUserId, request.EmployeeId };
        if (request.TargetUserId.HasValue && request.TargetUserId.Value != Guid.Empty)
        {
            userIdsToLoad.Add(request.TargetUserId.Value);
        }

        var loadedUsers = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .Include(u => u.Department)
            .Where(u => u.TenantId == request.TenantId && userIdsToLoad.Contains(u.Id))
            .ToListAsync(ct);

        var callerUser = loadedUsers.FirstOrDefault(u => u.Id == callerUserId);
        if (callerUser == null || !callerUser.IsActive)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Người thực hiện không hợp lệ hoặc đã bị vô hiệu hóa.");
        }

        var isCallerTenantAdmin = callerUser.UserRoles.Any(ur => ur.Role != null && (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "Admin"));
        var isCallerDeptAdmin = callerUser.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");

        if (!isCallerTenantAdmin && !isCallerDeptAdmin)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Bạn không có quyền thực hiện chức năng vô hiệu hóa nhân viên.");
        }

        // =========================================================================
        // PREFLIGHT 3: KIỂM TRA NHÂN VIÊN CẦN OFFBOARD
        // =========================================================================
        var employee = loadedUsers.FirstOrDefault(u => u.Id == request.EmployeeId);
        if (employee == null)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Nhân viên cần vô hiệu hóa không tồn tại.");
        }

        if (!employee.IsActive)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Tài khoản nhân viên cần vô hiệu hóa không tồn tại hoặc đã bị khóa trước đó.");
        }

        var isTargetDeptAdmin = employee.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");
        var isTargetTenantAdmin = employee.UserRoles.Any(ur => ur.Role != null && (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "Admin"));

        if (isTargetDeptAdmin || isTargetTenantAdmin)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Tài khoản chỉ định không phải là Nhân viên (Employee). Vui lòng sử dụng chức năng bàn giao Trưởng phòng tương ứng.");
        }

        var isEmployeeRole = employee.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "Employee");
        if (!isEmployeeRole)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Tài khoản chỉ định không phải là Nhân viên (Employee).");
        }

        // Kiểm tra thẩm quyền phòng ban của Trưởng phòng (Cross-Department IDOR Prevention)
        if (isCallerDeptAdmin && !isCallerTenantAdmin)
        {
            if (callerUser.DepartmentId != employee.DepartmentId)
            {
                return Result<OffboardEmployeeResultDto>.Failure("Trưởng phòng chỉ có quyền vô hiệu hóa nhân viên thuộc phòng ban của mình.");
            }
        }

        var deptId = employee.DepartmentId;
        if (!deptId.HasValue)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Nhân viên chưa được liên kết với phòng ban nào.");
        }

        // =========================================================================
        // PREFLIGHT 4: XÁC ĐỊNH KỊCH BẢN & NGƯỜI TIẾP NHẬN
        // =========================================================================
        User? targetUser = null;
        EmployeeHandoverScenario scenario;
        string? invitationTokenString = null;
        bool hasNewEmployeeEmail = !string.IsNullOrWhiteSpace(request.NewEmployeeEmail);
        User? existingNewEmployee = null;

        if (hasNewEmployeeEmail)
        {
            scenario = EmployeeHandoverScenario.InviteNewEmployee;
            var normalizedEmail = request.NewEmployeeEmail!.Trim().ToLowerInvariant();

            // Kiểm tra trùng email người mới và tái sử dụng danh tính (Reactivation)
            existingNewEmployee = await _context.Users
                .IgnoreQueryFilters()
                .Include(u => u.UserRoles)
                .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, ct);

            if (existingNewEmployee != null && existingNewEmployee.IsActive)
            {
                return Result<OffboardEmployeeResultDto>.Failure($"Email '{request.NewEmployeeEmail}' đã tồn tại trong hệ thống. Vui lòng chọn người dùng có sẵn hoặc sử dụng email khác.");
            }
        }
        else
        {
            targetUser = loadedUsers.FirstOrDefault(u => u.Id == request.TargetUserId!.Value);
            if (targetUser == null || !targetUser.IsActive)
            {
                return Result<OffboardEmployeeResultDto>.Failure("Người tiếp nhận bàn giao không tồn tại hoặc đang bị vô hiệu hóa.");
            }

            // A lifecycle administrator may initiate offboarding but cannot become a sharing recipient.
            if (targetUser.UserRoles.Any(ur => ur.Role != null &&
                (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "Admin" || ur.Role.Name == "SystemAdmin")))
                return Result<OffboardEmployeeResultDto>.Failure("Tài khoản quản trị tổ chức hoặc hệ thống không tham gia nhận chia sẻ.");
            if (!targetUser.UserRoles.Any(ur => ur.Role != null &&
                (ur.Role.Name == "Employee" || ur.Role.Name == "DepartmentAdmin")))
                return Result<OffboardEmployeeResultDto>.Failure("Người tiếp nhận phải là Nhân viên hoặc Trưởng phòng.");

            var isTargetLead = targetUser.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");
            if (isTargetLead)
            {
                // Kịch bản 2: Trưởng phòng Custody
                scenario = EmployeeHandoverScenario.DepartmentAdminCustody;
                if (targetUser.DepartmentId != deptId.Value)
                {
                    return Result<OffboardEmployeeResultDto>.Failure("Trưởng phòng tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc.");
                }
            }
            else
            {
                // Kịch bản 1: Đồng nghiệp cùng phòng
                scenario = EmployeeHandoverScenario.DesignatedColleague;
                if (targetUser.DepartmentId != deptId.Value)
                {
                    return Result<OffboardEmployeeResultDto>.Failure("Đồng nghiệp tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc.");
                }
            }
        }

        // =========================================================================
        // THỰC THI GIAO DỊCH ATOMIC TRONG TRANSACTION
        // =========================================================================
        OffboardEmployeeResultDto? resultDto = null;
        string? errorMessage = null;
        IReadOnlyList<Folder> rootFoldersToMove = Array.Empty<Folder>();
        IReadOnlyList<FileEntry> looseFilesToMove = Array.Empty<FileEntry>();
        Guid handoverFolderId = Guid.Empty;

        var strategy = _context.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                try
                {
                    // -----------------------------------------------------------------
                    // BƯỚC 1: KHÓA QUYỀN TỨC THÌ (Zero-Day Revocation qua Core Engine)
                    // -----------------------------------------------------------------
                    var revokeResult = await _dataHandoverEngine.RevokeUserAccessAsync(employee.Id, ct);

                    // -----------------------------------------------------------------
                    // BƯỚC 2a: CHUYỂN THẬT TỆP LIÊN KẾT VÀO KHO CHUNG (Task 5)
                    // -----------------------------------------------------------------
                    // Quota for materialized files is already moved inside MaterializeAsync.
                    // The resulting FileIds are DepartmentShared files and do not need physical relocation.
                    _ = await _materializer.MaterializeAsync(employee.Id, ct);

                    // -----------------------------------------------------------------
                    // BƯỚC 2: THU HỒI 100% QUOTA VỀ QUỸ PHÒNG BAN (Zero Quota Leakage)
                    // -----------------------------------------------------------------
                    await _quotaAllocationService.TransferOwnerAsync(
                        fromKind: QuotaOwnerKind.User,
                        fromId: employee.Id,
                        toKind: QuotaOwnerKind.DepartmentShared,
                        toId: deptId.Value,
                        ct: ct);

                    // -----------------------------------------------------------------
                    // BƯỚC 3: BÀN GIAO TÀI SẢN VỀ KHO CHUNG PHÒNG BAN (DepartmentShared)
                    // -----------------------------------------------------------------
                    var transferRequest = new TransferAssetsRequest(
                        TenantId: request.TenantId,
                        SourceUserId: employee.Id,
                        SourceUserFullName: employee.FullName,
                        DestinationDriveKind: DriveKind.DepartmentShared,
                        DestinationDriveOwnerId: deptId.Value,
                        OwningDepartmentId: deptId.Value
                    );

                    // Keep asset transfer, invitation, folder grant and audit in the caller's transaction.
                    var transferResult = await _dataHandoverEngine.TransferUserAssetsAsync(transferRequest, ct, autoSaveChanges: false);
                    handoverFolderId = transferResult.HandoverFolderId;
                    rootFoldersToMove = transferResult.RootFoldersToMove;
                    looseFilesToMove = transferResult.LooseFilesToMove;

                    // -----------------------------------------------------------------
                    // BƯỚC 4: ĐIỀU PHỐI KỊCH BẢN & PHÂN QUYỀN CHỈ ĐỌC (Phương án A)
                    // -----------------------------------------------------------------
                    if (scenario == EmployeeHandoverScenario.InviteNewEmployee)
                    {
                        var employeeRole = await _context.Roles.FirstOrDefaultAsync(r => r.Name == "Employee", ct);
                        if (employeeRole == null)
                        {
                            errorMessage = "Không tìm thấy cấu hình vai trò Nhân viên (Employee).";
                            await transaction.RollbackAsync(ct);
                            return;
                        }

                        if (existingNewEmployee != null)
                        {
                            targetUser = existingNewEmployee;
                            targetUser.FirstName = request.NewEmployeeFirstName!.Trim();
                            targetUser.LastName = request.NewEmployeeLastName!.Trim();
                            targetUser.PhoneNumber = string.IsNullOrWhiteSpace(request.NewEmployeePhoneNumber) ? null : request.NewEmployeePhoneNumber.Trim();
                            targetUser.TenantId = request.TenantId;
                            targetUser.DepartmentId = deptId.Value;
                            targetUser.IsActive = true;
                            targetUser.EmailConfirmed = false;
                            targetUser.CreatedByUserId = callerUserId;
                            targetUser.AuthorizationVersion = checked(targetUser.AuthorizationVersion + 1);
                            targetUser.UpdatedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            targetUser = new User
                            {
                                Id = Guid.NewGuid(),
                                Email = request.NewEmployeeEmail!.Trim(),
                                FirstName = request.NewEmployeeFirstName!.Trim(),
                                LastName = request.NewEmployeeLastName!.Trim(),
                                PhoneNumber = string.IsNullOrWhiteSpace(request.NewEmployeePhoneNumber) ? null : request.NewEmployeePhoneNumber.Trim(),
                                TenantId = request.TenantId,
                                DepartmentId = deptId.Value,
                                IsActive = true,
                                EmailConfirmed = false,
                                CreatedByUserId = callerUserId
                            };
                            await _context.Users.AddAsync(targetUser, ct);
                        }

                        var hasEmployeeRole = targetUser.UserRoles.Any(ur => ur.RoleId == employeeRole.Id);
                        if (!hasEmployeeRole)
                        {
                            var newUserRole = new UserRole
                            {
                                Id = Guid.NewGuid(),
                                UserId = targetUser.Id,
                                RoleId = employeeRole.Id,
                                User = targetUser,
                                Role = employeeRole
                            };
                            targetUser.UserRoles.Add(newUserRole);
                            _context.UserRoles.Add(newUserRole);
                        }

                        // Phát lời mời qua IInvitationIssuer (DMS không lưu token; Auth sở hữu)
                        invitationTokenString = await _invitationIssuer.IssueAsync(targetUser, "EmployeeInvitation", TimeSpan.FromHours(48), ct);
                    }

                    // Share the handover container using the existing inheritable folder ACL model.
                    // The transfer engine already emits per-file permission events in this transaction.
                    if (targetUser != null && scenario != EmployeeHandoverScenario.DepartmentAdminCustody)
                    {
                        var handoverFolder = _context.Folders.Local.Single(f => f.Id == handoverFolderId);
                        handoverFolder.AuthorizationVersion = checked(handoverFolder.AuthorizationVersion + 1);
                        _context.ResourceGrants.Add(new ResourceGrant
                        {
                            Id = Guid.NewGuid(), TenantId = request.TenantId,
                            ResourceKind = ResourceKind.Folder, ResourceId = handoverFolderId,
                            PrincipalKind = PrincipalKind.User, PrincipalId = targetUser.Id,
                            Role = ResourceRole.Viewer, ExpiresAt = null
                        });
                    }

                    // -----------------------------------------------------------------
                    // BƯỚC 5: AUDIT LOG
                    // -----------------------------------------------------------------
                    var auditLog = new AuditLog
                    {
                        Id = Guid.NewGuid(),
                        TenantId = request.TenantId,
                        UserId = callerUserId,
                        Action = "OFFBOARD_EMPLOYEE",
                        EntityName = "User",
                        EntityId = employee.Id,
                        Details = $"Vô hiệu hóa Nhân viên '{employee.FullName}' ({employee.Email}). Kịch bản: {scenario}. Đã chuyển {transferResult.TransferredFilesCount} files ({transferResult.TransferredBytes} bytes) vào Kho chung phòng ban. Thư mục bàn giao: '{transferResult.HandoverFolderName}'. Chế độ: Read-Only Snapshot (Viewer). Lý do: {request.HandoverReason ?? "N/A"}",
                        CreatedAt = DateTime.UtcNow
                    };
                    _context.AuditLogs.Add(auditLog);

                    // Ghi audit tạm quản lý nếu TenantAdmin đang tạm quản lý phòng này
                    if (isCallerTenantAdmin && employee.DepartmentId.HasValue)
                    {
                        var actingRole = await _departmentAuthority.GetActingRoleAsync(
                            callerUserId, employee.DepartmentId.Value, ct);
                        _departmentAuthority.AddInterimAuditIfNeeded(actingRole, employee.DepartmentId.Value,
                            "OFFBOARD_EMPLOYEE", "User", employee.Id,
                            $"Vô hiệu hóa Nhân viên '{employee.FullName}' ({employee.Email}).");
                    }

                    // Identity deactivation outbox is written via coordinator after the transaction commits
                    // (spec §7.2: block Redis first, then write outbox). IsActive=false and AuthorizationVersion++
                    // are already applied by DataHandoverEngine.TransferUserAssetsAsync above.
                    await _context.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);

                    resultDto = new OffboardEmployeeResultDto(
                        OffboardedUserId: employee.Id,
                        TargetUserId: targetUser!.Id,
                        TargetUserName: targetUser.FullName,
                        Scenario: scenario,
                        HandoverFolderId: transferResult.HandoverFolderId,
                        HandoverFolderName: transferResult.HandoverFolderName,
                        TransferredFilesCount: transferResult.TransferredFilesCount,
                        TransferredBytes: transferResult.TransferredBytes,
                        TransferredFoldersCount: transferResult.TransferredFoldersCount,
                        AbortedUploadSessionsCount: revokeResult.AbortedUploadSessionsCount,
                        ReclaimedQuotaBytes: revokeResult.ReclaimedQuotaBytes,
                        OffboardedAt: DateTime.UtcNow
                    );

                    // -----------------------------------------------------------------
                    // PHYSICAL MOVE BEST-EFFORT NGOÀI TRANSACTION
                    // -----------------------------------------------------------------
                    var driveRef = new DriveRef(DriveKind.DepartmentShared, deptId.Value, request.TenantId, deptId);
                    foreach (var rootFolder in rootFoldersToMove)
                    {
                        try
                        {
                            await _physicalMoveService.MoveAsync(
                                StorageNode.ForFolder(rootFolder.Id),
                                StorageNode.ForFolder(handoverFolderId),
                                driveRef, CancellationToken.None);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Physical move best-effort failed for folder {FolderId}", rootFolder.Id);
                        }
                    }

                    foreach (var looseFile in looseFilesToMove)
                    {
                        try
                        {
                            if (looseFile.StorageProviderId.HasValue)
                            {
                                var externalHandover = await _context.ExternalFolders.AsNoTracking()
                                    .FirstOrDefaultAsync(ef =>
                                        ef.NodeId == handoverFolderId &&
                                        ef.NodeKind == ExternalFolderNodeKind.Folder &&
                                        ef.StorageProviderId == looseFile.StorageProviderId.Value,
                                        CancellationToken.None);

                                if (externalHandover is not null)
                                {
                                    var provider = await _context.StorageProviders.AsNoTracking()
                                        .FirstOrDefaultAsync(p => p.Id == looseFile.StorageProviderId.Value, CancellationToken.None);

                                    if (provider is not null)
                                    {
                                        var storageService = _storageServiceFactory.CreateService(provider);
                                        await storageService.MoveItemAsync(looseFile.StorageKey, externalHandover.ExternalFolderId, CancellationToken.None);
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Physical move best-effort failed for loose file {FileId}", looseFile.Id);
                        }
                    }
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
            _logger.LogWarning(ex, "BusinessRule violation during offboard employee {EmployeeId}", request.EmployeeId);
            return Result<OffboardEmployeeResultDto>.Failure(ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong quá trình Offboard Nhân viên: {EmployeeId}", request.EmployeeId);
            return Result<OffboardEmployeeResultDto>.Failure("Đã xảy ra lỗi, vui lòng thử lại.");
        }

        if (resultDto == null)
        {
            return Result<OffboardEmployeeResultDto>.Failure(errorMessage ?? "Dữ liệu không hợp lệ hoặc không đủ quyền thực hiện.");
        }

        // Spec §7.2: block Redis first (via coordinator), then sync Auth via outbox.
        // The employee entity has IsActive=false and AuthorizationVersion already bumped from the transaction above.
        var empScopeKey = employee.TenantId.HasValue ? $"tenant:{employee.TenantId}" : "global";
        var empHashKey = ComputeHash256($"user-offboard:{employee.Id:N}:{employee.AuthorizationVersion}");
        if (_coordinator != null)
        {
            await _coordinator.ExecuteAsync(
                new MutationRequest(empScopeKey, empHashKey, empHashKey),
                callerUserId,
                async oCt => { await _identitySync.EnqueueProvisionAsync(employee, oCt); },
                ct);
        }
        else
        {
            await _identitySync.EnqueueProvisionAsync(employee, ct);
            await _context.SaveChangesAsync(ct);
        }

        // Đồng bộ Scope phòng ban lên Redis (đặc biệt khi có nhân viên thay thế được mời)
        if (_coordinator != null && deptId.HasValue)
        {
            var deptScopeKey = $"department:{deptId.Value}";
            var deptHashKey = ComputeHash256($"employee-offboard-dept:{deptId.Value:N}:{employee.AuthorizationVersion}:{targetUser?.Id.ToString("N") ?? ""}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(deptScopeKey, deptHashKey, deptHashKey),
                callerUserId,
                _ => Task.CompletedTask,
                ct);
        }

        // Task 11: kiểm tra khoá/mở khoá kho dùng chung sau khi offboard (quota được trả lại DepartmentShared)
        if (_lockMonitor != null) await _lockMonitor.ReevaluateAsync(new LockReevaluation(
            request.TenantId,
            deptId.Value,
            new[] { new QuotaOwnerRef(QuotaOwnerKind.DepartmentShared, deptId.Value) },
            true), CancellationToken.None);

        // =========================================================================
        // POST-COMMIT: GỬI GMAIL MỜI NHÂN VIÊN MỚI (NON-BLOCKING)
        // =========================================================================
        if (scenario == EmployeeHandoverScenario.InviteNewEmployee && targetUser != null && !string.IsNullOrEmpty(invitationTokenString))
        {
            try
            {
                await _emailService.SendUserActivationEmailAsync(
                    toEmail: targetUser.Email,
                    recipientName: targetUser.FullName,
                    token: invitationTokenString,
                    cancellationToken: CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gửi email kích hoạt tới '{Email}'.", targetUser.Email);
            }
        }

        return Result<OffboardEmployeeResultDto>.Success(resultDto);
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
