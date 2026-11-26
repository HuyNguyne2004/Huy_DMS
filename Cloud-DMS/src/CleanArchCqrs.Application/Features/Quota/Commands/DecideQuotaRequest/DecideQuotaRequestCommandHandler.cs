using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using System.Data;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;

/// <summary>
/// Duyệt đủ / duyệt một phần yêu cầu tăng quota (T-19, T-20, T-22; BR-05, BR-09, E-04).
/// Quyền duyệt theo cơ cấu tổ chức (<see cref="IQuotaApproverRouting"/>); kiểm tra đủ quota theo NGUỒN CẤP
/// của người yêu cầu (<see cref="IQuotaSourceResolver"/>), không theo vai trò người duyệt. SystemAdmin duyệt
/// hộ DepartmentAdmin khi tổ chức thiếu thì bù phần thiếu cho tổ chức từ tài khoản lưu trữ được chọn.
/// Toàn bộ thao tác chạy trong MỘT DB transaction; chống race condition (2 duyệt, hoặc duyệt + huỷ
/// đồng thời trên cùng request) bằng optimistic concurrency qua RowVersion của QuotaRequest: thao tác
/// đến sau sẽ nhận DbUpdateConcurrencyException → rollback toàn bộ → trả lỗi rõ ràng.
/// </summary>
public class DecideQuotaRequestCommandHandler : IRequestHandler<DecideQuotaRequestCommand, Result<QuotaRequestDto>>
{
    private const string NotAllowedMessage = "Bạn không có quyền xử lý yêu cầu này.";

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaApproverRouting _approverRouting;
    private readonly IQuotaSourceResolver _quotaSourceResolver;
    private readonly IQuotaNotificationService _quotaNotificationService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IExternalFolderService _externalFolderService;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IQuotaLockMonitor _lockMonitor;
    private readonly ILogger<DecideQuotaRequestCommandHandler> _logger;
    private readonly IAccountFolderProvisioningService? _folderProvisioning;

    public DecideQuotaRequestCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaApproverRouting approverRouting,
        IQuotaSourceResolver quotaSourceResolver,
        IQuotaNotificationService quotaNotificationService,
        IQuotaFeatureGate quotaFeatureGate,
        IQuotaAllocationService quotaAllocationService,
        IExternalFolderService externalFolderService,
        IStorageServiceFactory storageServiceFactory,
        ILogger<DecideQuotaRequestCommandHandler> logger)
        : this(context, currentUserService, approverRouting, quotaSourceResolver, quotaNotificationService, quotaFeatureGate, quotaAllocationService, externalFolderService, storageServiceFactory, null, logger) {}

    public DecideQuotaRequestCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaApproverRouting approverRouting,
        IQuotaSourceResolver quotaSourceResolver,
        IQuotaNotificationService quotaNotificationService,
        IQuotaFeatureGate quotaFeatureGate,
        IQuotaAllocationService quotaAllocationService,
        IExternalFolderService externalFolderService,
        IStorageServiceFactory storageServiceFactory,
        IQuotaLockMonitor? lockMonitor = null,
        ILogger<DecideQuotaRequestCommandHandler>? logger = null,
        IAccountFolderProvisioningService? folderProvisioning = null)
    {
        _folderProvisioning = folderProvisioning;
        _context = context;
        _currentUserService = currentUserService;
        _approverRouting = approverRouting;
        _quotaSourceResolver = quotaSourceResolver;
        _quotaNotificationService = quotaNotificationService;
        _quotaFeatureGate = quotaFeatureGate;
        _quotaAllocationService = quotaAllocationService;
        _externalFolderService = externalFolderService;
        _storageServiceFactory = storageServiceFactory;
        _lockMonitor = lockMonitor;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<DecideQuotaRequestCommandHandler>.Instance;
    }

    /// <summary>Kết quả của một lần chạy transaction: provider được cấp quota ở cấp Tenant (nếu có) và thông tin monitor khoá.</summary>
    private sealed record DecisionOutcome(Result<QuotaRequestDto> Result, Guid? TenantId, Guid? TenantGrantProviderId, Guid? MonitorTenantId = null, Guid? MonitorDeptId = null,
        QuotaOwnerKind? TargetKind = null, Guid? TargetId = null);

    public async Task<Result<QuotaRequestDto>> Handle(
        DecideQuotaRequestCommand request,
        CancellationToken cancellationToken)
    {
        // 0. T-45: feature flag theo tenant.
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
        {
            return Result<QuotaRequestDto>.Failure(QuotaRequestMessages.FeatureDisabled);
        }

        if (!_currentUserService.UserId.HasValue)
        {
            return Result<QuotaRequestDto>.Failure("Không xác định được người dùng.");
        }

        var currentUserId = _currentUserService.UserId.Value;

        // Execution strategy bắt buộc khi dùng transaction thủ công với EnableRetryOnFailure (MySQL).
        // Lỗi transient (ví dụ deadlock 1213) sẽ chạy lại toàn bộ lambda trong transaction mới.
        var strategy = _context.Database.CreateExecutionStrategy();

        var outcome = await strategy.ExecuteAsync(async () =>
        {
            // Mỗi lần thử (kể cả retry) phải đọc lại dữ liệu mới từ DB, không dùng entity đã sửa dở
            // của lần thử trước còn trong ChangeTracker.
            _context.ChangeTracker.Clear();

            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

            try
            {
                return await DecideInTransactionAsync(request, currentUserId, transaction, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // RowVersion của QuotaRequest đã đổi giữa lúc đọc và lúc ghi (người khác đã duyệt/từ chối/
                // huỷ đồng thời). Rollback TOÀN BỘ: không tăng quota, không tạo grant, không ghi history.
                await transaction.RollbackAsync(CancellationToken.None);
                _context.ChangeTracker.Clear();
                return new DecisionOutcome(
                    Result<QuotaRequestDto>.Failure(QuotaRequestMessages.ConcurrencyConflict), null, null);
            }
        });

        var result = outcome.Result;

        // T-27: gửi notification/email và gọi provider SAU khi toàn bộ execution strategy đã trả về thành
        // công — TUYỆT ĐỐI không đặt trong lambda phía trên, vì execution strategy có thể retry toàn bộ
        // lambda khi gặp lỗi transient và sẽ gửi trùng notification/email nếu đặt bên trong.
        if (result.IsSuccess)
        {
            if (outcome.TenantId.HasValue && outcome.TenantGrantProviderId.HasValue)
            {
                await EnsureTenantFolderAsync(outcome.TenantId.Value, outcome.TenantGrantProviderId.Value, cancellationToken);
            }

            // Phần quota vừa duyệt cho Department/User/Kho chung có thể nằm trên tài khoản lưu trữ mới
            // → tạo folder gốc của chủ nhận ở đó ngay. Best-effort (service không ném lỗi).
            if (_folderProvisioning != null && outcome.TargetKind is { } targetKind
                && targetKind != QuotaOwnerKind.Tenant && outcome.TargetId.HasValue)
            {
                await _folderProvisioning.EnsureQuotaOwnerFoldersAsync(targetKind, outcome.TargetId.Value, cancellationToken);
            }

            var decidedRequest = await _context.QuotaRequests
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == request.RequestId, cancellationToken);

            var requester = decidedRequest == null
                ? null
                : await _context.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.Id == decidedRequest.RequesterId, cancellationToken);

            if (decidedRequest != null && requester != null)
            {
                if (decidedRequest.Status == QuotaRequestStatus.Approved)
                {
                    await _quotaNotificationService.NotifyQuotaRequestApprovedAsync(decidedRequest, requester, cancellationToken);
                }
                else if (decidedRequest.Status == QuotaRequestStatus.PartiallyApproved)
                {
                    await _quotaNotificationService.NotifyQuotaRequestPartiallyApprovedAsync(decidedRequest, requester, cancellationToken);
                }
            }

            // Task 11: kiểm tra khoá/mở khoá sau khi cấp quota
            if (outcome.MonitorTenantId.HasValue)
            {
                if (_lockMonitor != null) await _lockMonitor.ReevaluateAsync(new LockReevaluation(
                    outcome.MonitorTenantId.Value,
                    outcome.MonitorDeptId,
                    Array.Empty<QuotaOwnerRef>(),
                    true), cancellationToken);
            }
        }

        return result;
    }

    /// <summary>
    /// MPFT 6.1: tổ chức có quota trên một tài khoản lưu trữ → đảm bảo folder tổ chức tồn tại trên tài
    /// khoản đó. Best-effort: lỗi chỉ ghi log, không ảnh hưởng quyết định duyệt đã commit.
    /// </summary>
    private async Task EnsureTenantFolderAsync(Guid tenantId, Guid storageProviderId, CancellationToken cancellationToken)
    {
        try
        {
            var provider = await _context.StorageProviders
                .FirstOrDefaultAsync(p => p.Id == storageProviderId, cancellationToken);
            if (provider != null)
            {
                var storage = _storageServiceFactory.CreateService(provider);
                using var storageLease = storage as IDisposable;
                await _externalFolderService.EnsureFolderAsync(provider, storage,
                    new StorageNode(ExternalFolderNodeKind.Tenant, tenantId), cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort EnsureFolderAsync for tenant {TenantId} failed after quota grant.", tenantId);
        }
    }

    private async Task<DecisionOutcome> DecideInTransactionAsync(
        DecideQuotaRequestCommand request,
        Guid currentUserId,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        // Mọi nhánh lỗi (kể cả sau GrantAsync) đi qua Fail: rollback + xoá ChangeTracker để không có gì
        // được lưu.
        async Task<DecisionOutcome> Fail(string error)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            return new DecisionOutcome(Result<QuotaRequestDto>.Failure(error), null, null);
        }

        // 1. Load CÓ TRACKING (cần RowVersion gốc để UPDATE ... WHERE RowVersion = @original).
        var quotaRequest = await _context.QuotaRequests
            .FirstOrDefaultAsync(r => r.Id == request.RequestId, cancellationToken);

        if (quotaRequest == null)
        {
            return await Fail("Yêu cầu tăng quota không tồn tại.");
        }

        // 2. Chỉ xử lý request đang Pending. Kiểm tra TRƯỚC quyền: request đã rời Pending cũng làm
        // CanActAsync trả false, cần giữ đúng thông báo AlreadyDecided.
        if (quotaRequest.Status != QuotaRequestStatus.Pending)
        {
            return await Fail(QuotaRequestMessages.AlreadyDecided);
        }

        // 3. Quyền duyệt theo cơ cấu tổ chức (không dùng ApproverId snapshot).
        var scope = await _approverRouting.GetScopeAsync(currentUserId, cancellationToken);
        if (scope == null || !await _approverRouting.CanActAsync(quotaRequest.Id, scope, cancellationToken))
        {
            // CanActAsync đọc lại DB và đòi Pending: request bị người khác xử lý ngay sau bước 2 thì báo
            // AlreadyDecided thay vì "không có quyền".
            var stillPending = await _context.QuotaRequests.AsNoTracking()
                .AnyAsync(r => r.Id == quotaRequest.Id && r.Status == QuotaRequestStatus.Pending, cancellationToken);
            return await Fail(stillPending ? NotAllowedMessage : QuotaRequestMessages.AlreadyDecided);
        }

        // 4. T-20: không vượt mức yêu cầu.
        var approved = request.ApprovedAdditionalBytes;
        if (approved > quotaRequest.RequestedAdditionalBytes)
        {
            return await Fail(
                $"Dung lượng duyệt ({FormatBytes(approved)}) không được vượt quá mức yêu cầu " +
                $"({FormatBytes(quotaRequest.RequestedAdditionalBytes)}).");
        }

        // 5. BR-09: target là quota của NGƯỜI YÊU CẦU, nguồn cấp theo vai trò của họ.
        var requester = await _context.Users
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == quotaRequest.RequesterId, cancellationToken);

        if (requester == null)
        {
            return await Fail("Người yêu cầu không tồn tại.");
        }

        var sourceResult = await _quotaSourceResolver.ResolveAsync(requester, cancellationToken);
        if (sourceResult.IsFailure)
        {
            return await Fail(sourceResult.Error!);
        }

        var source = sourceResult.Value!;
        Guid? tenantId = null;
        Guid? tenantGrantProviderId = null;
        QuotaHistory? topUpHistory = null;
        var now = DateTime.UtcNow;

        // 6. Kiểm tra đủ quota theo nguồn cấp (spec §4.3).
        switch (source.TargetKind)
        {
            case QuotaOwnerKind.Tenant:
                // TenantAdmin: không có nguồn cấp phía trên; SystemAdmin chọn tài khoản lưu trữ, dung lượng
                // trống của tài khoản được kiểm trong GrantAsync.
                if (!request.StorageProviderId.HasValue)
                {
                    return await Fail("Vui lòng chọn tài khoản lưu trữ để cấp quota cho Tenant.");
                }

                tenantId = source.TargetId;
                tenantGrantProviderId = request.StorageProviderId;
                break;

            case QuotaOwnerKind.User:
            {
                var remaining = source.SourceRemainingBytes ?? 0;
                if (approved > remaining)
                {
                    return await Fail(
                        $"Dung lượng duyệt ({FormatBytes(approved)}) vượt quá quota còn lại của phòng ban. " +
                        $"Phòng ban còn: {FormatBytes(remaining)}.");
                }

                break;
            }

            case QuotaOwnerKind.Department:
            {
                var remaining = source.SourceRemainingBytes ?? 0;
                if (approved <= remaining)
                {
                    break;
                }

                if (scope.Role != QuotaAccountRoles.SystemAdmin)
                {
                    return await Fail(
                        $"Dung lượng duyệt ({FormatBytes(approved)}) vượt quá quota còn lại của tổ chức. " +
                        $"Tổ chức còn: {FormatBytes(remaining)}.");
                }

                // SystemAdmin không bị giới hạn bởi quota tổ chức: bù phần thiếu cho tổ chức từ tài khoản
                // lưu trữ được chọn (vĩnh viễn, spec §4.7), TRƯỚC khi cắt cho phòng ban.
                if (!request.StorageProviderId.HasValue)
                {
                    return await Fail(
                        $"Tổ chức chỉ còn {FormatBytes(remaining)}. Vui lòng chọn tài khoản lưu trữ để bù phần thiếu.");
                }

                var providerId = request.StorageProviderId.Value;
                var shortfall = approved - remaining;
                var sourceTenantId = source.SourceId!.Value;
                QuotaAllocationChange topUp;
                try
                {
                    topUp = await _quotaAllocationService.GrantAsync(
                        QuotaOwnerKind.Tenant, sourceTenantId, shortfall, providerId, cancellationToken);
                }
                catch (BusinessRuleException ex)
                {
                    return await Fail(ex.Message);
                }

                tenantId = sourceTenantId;
                tenantGrantProviderId = providerId;
                topUpHistory = new QuotaHistory
                {
                    Id = Guid.NewGuid(),
                    AccountId = requester.Id,
                    QuotaRequestId = quotaRequest.Id,
                    EventType = QuotaHistoryEventType.Approved,
                    OldQuotaBytes = topUp.OldTotalBytes,
                    NewQuotaBytes = topUp.NewTotalBytes,
                    Note = $"Bù {shortfall} byte cho tổ chức từ tài khoản lưu trữ do System admin chọn để duyệt yêu cầu.",
                    OccurredAt = now
                };
                break;
            }

            default:
                return await Fail("Không xác định được hạn mức cần tăng cho người yêu cầu.");
        }

        // 7. Cấp cho target qua IQuotaAllocationService (tự chia theo FIFO, tự đồng bộ số tổng).
        var oldQuotaBytes = source.TargetCurrentBytes;
        long newQuotaBytes;
        try
        {
            var allocationChange = await _quotaAllocationService.GrantAsync(
                source.TargetKind,
                source.TargetId,
                approved,
                source.TargetKind == QuotaOwnerKind.Tenant ? request.StorageProviderId : null,
                cancellationToken);
            newQuotaBytes = allocationChange.NewTotalBytes;
        }
        catch (BusinessRuleException ex)
        {
            return await Fail(ex.Message);
        }

        // 8. Cập nhật request.
        var isFullApproval = approved == quotaRequest.RequestedAdditionalBytes;
        quotaRequest.ApprovedAdditionalBytes = approved;
        quotaRequest.Status = isFullApproval ? QuotaRequestStatus.Approved : QuotaRequestStatus.PartiallyApproved;
        quotaRequest.PendingUniquenessKey = null; // I-2: rời Pending → giải phóng khoá BR-01.
        quotaRequest.DecidedAt = now;
        quotaRequest.DecidedByUserId = currentUserId;

        // 9. Quota tạm thời → QuotaGrant chỉ cho phần cấp cho target (phần bù cho tổ chức là vĩnh viễn).
        if (quotaRequest.IsTemporary)
        {
            if (!quotaRequest.ExpiresAt.HasValue)
            {
                return await Fail("Yêu cầu tạm thời thiếu thời hạn hết hạn (ExpiresAt).");
            }

            await _context.QuotaGrants.AddAsync(new QuotaGrant
            {
                Id = Guid.NewGuid(),
                QuotaRequestId = quotaRequest.Id,
                AccountId = requester.Id,
                // I-1: lưu đúng field đã tăng ở bước 7 để worker hết hạn trừ đúng field này.
                TargetKind = ToGrantTargetKind(source.TargetKind),
                TargetEntityId = source.TargetId,
                GrantedBytes = approved,
                ExpiresAt = quotaRequest.ExpiresAt.Value,
                Status = QuotaGrantStatus.Active
            }, cancellationToken);
        }

        // 10. Lịch sử (append-only): bước bù cho tổ chức (nếu có) rồi bước cấp cho target.
        if (topUpHistory != null)
        {
            await _context.QuotaHistories.AddAsync(topUpHistory, cancellationToken);
        }

        await _context.QuotaHistories.AddAsync(new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = requester.Id,
            QuotaRequestId = quotaRequest.Id,
            EventType = isFullApproval ? QuotaHistoryEventType.Approved : QuotaHistoryEventType.PartiallyApproved,
            OldQuotaBytes = oldQuotaBytes,
            NewQuotaBytes = newQuotaBytes,
            Note = isFullApproval
                ? $"Duyệt đủ {approved} byte."
                : $"Duyệt một phần {approved}/{quotaRequest.RequestedAdditionalBytes} byte.",
            OccurredAt = now
        }, cancellationToken);

        // 11. Ghi + commit. DbUpdateConcurrencyException (RowVersion lệch) được bắt ở Handle → rollback.
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // Xác định phạm vi monitor khoá: deptId của chủ nhận, null nếu chủ là Tenant
        Guid? monitorDeptId = source.TargetKind switch
        {
            QuotaOwnerKind.Department => source.TargetId,
            QuotaOwnerKind.DepartmentShared => source.TargetId,
            QuotaOwnerKind.User => requester.DepartmentId,
            _ => null
        };

        return new DecisionOutcome(
            Result<QuotaRequestDto>.Success(QuotaRequestDto.FromEntity(quotaRequest)), tenantId, tenantGrantProviderId,
            MonitorTenantId: requester.TenantId, MonitorDeptId: monitorDeptId,
            TargetKind: source.TargetKind, TargetId: source.TargetId);
    }

    private static string ToGrantTargetKind(QuotaOwnerKind kind) => kind switch
    {
        QuotaOwnerKind.User => QuotaGrantTargetKind.User,
        QuotaOwnerKind.Department => QuotaGrantTargetKind.Department,
        QuotaOwnerKind.Tenant => QuotaGrantTargetKind.Tenant,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}
