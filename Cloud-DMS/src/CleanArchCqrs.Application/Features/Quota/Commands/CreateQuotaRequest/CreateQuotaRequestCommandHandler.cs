using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Quota.Commands.CreateQuotaRequest;

/// <summary>
/// Xử lý tạo yêu cầu tăng quota lưu trữ (BR-01, BR-05, BR-08, T-14).
/// </summary>
public class CreateQuotaRequestCommandHandler : IRequestHandler<CreateQuotaRequestCommand, Result<QuotaRequestDto>>
{
    private const string StorageQuotaType = "Storage";

    private const string PendingRequestExistsMessage =
        "Bạn đã có một yêu cầu đang chờ duyệt cho loại quota này. Vui lòng huỷ yêu cầu cũ trước khi tạo yêu cầu mới.";

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaNotificationService _quotaNotificationService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;
    private readonly IQuotaApproverRouting _approverRouting;
    private readonly IQuotaSourceResolver _sourceResolver;
    private readonly ILogger<CreateQuotaRequestCommandHandler> _logger;

    public CreateQuotaRequestCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaNotificationService quotaNotificationService,
        IQuotaFeatureGate quotaFeatureGate,
        IQuotaApproverRouting approverRouting,
        IQuotaSourceResolver sourceResolver,
        ILogger<CreateQuotaRequestCommandHandler> logger)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaNotificationService = quotaNotificationService;
        _quotaFeatureGate = quotaFeatureGate;
        _approverRouting = approverRouting;
        _sourceResolver = sourceResolver;
        _logger = logger;
    }

    public async Task<Result<QuotaRequestDto>> Handle(
        CreateQuotaRequestCommand request,
        CancellationToken cancellationToken)
    {
        // 0. T-45: feature flag theo tenant — chặn TRƯỚC mọi xử lý nghiệp vụ.
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
        {
            return Result<QuotaRequestDto>.Failure(QuotaRequestMessages.FeatureDisabled);
        }

        // 1. RequesterId lấy server-side, không nhận từ client (tránh giả mạo danh tính).
        if (!_currentUserService.UserId.HasValue)
        {
            return Result<QuotaRequestDto>.Failure("Không xác định được người dùng.");
        }

        var requesterId = _currentUserService.UserId.Value;

        // 2. BR-01: chỉ chặn khi đã có request CÙNG LOẠI đang ở trạng thái Pending.
        // Request đã Cancelled/Approved/PartiallyApproved/Rejected KHÔNG chặn tạo mới (T-16).
        var hasPendingRequest = await _context.QuotaRequests
            .AnyAsync(
                r => r.RequesterId == requesterId
                     && r.QuotaType == StorageQuotaType
                     && r.Status == QuotaRequestStatus.Pending,
                cancellationToken);

        if (hasPendingRequest)
        {
            return Result<QuotaRequestDto>.Failure(PendingRequestExistsMessage);
        }

        // 3. BR-08: người duyệt xác định theo cơ cấu tổ chức (không theo người tạo tài khoản).
        // Role đọc từ DB, không đọc từ JWT. SystemAdmin không có cấp trên nên bị chặn trước khi resolve.
        var requester = await _context.Users
            .Include(u => u.Department)
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == requesterId, cancellationToken);

        if (requester == null)
        {
            return Result<QuotaRequestDto>.Failure("Người dùng không tồn tại hoặc đã bị khóa.");
        }

        if (QuotaAccountRoles.Resolve(requester) == QuotaAccountRoles.SystemAdmin)
        {
            return Result<QuotaRequestDto>.Failure(
                "Tài khoản của bạn không có cấp trên để gửi yêu cầu tăng quota.");
        }

        // 4. Snapshot quota hiện tại của đối tượng được tăng (User/Department/Tenant theo vai trò).
        var sourceResult = await _sourceResolver.ResolveAsync(requester, cancellationToken, tracking: false);
        if (sourceResult.IsFailure)
        {
            return Result<QuotaRequestDto>.Failure(sourceResult.Errors);
        }

        var currentQuotaBytes = sourceResult.Value!.TargetCurrentBytes;

        var approverId = await _approverRouting.ResolvePrimaryApproverIdAsync(requester, cancellationToken);
        if (!approverId.HasValue)
        {
            return Result<QuotaRequestDto>.Failure("Hệ thống chưa có quản trị viên để duyệt yêu cầu của bạn.");
        }

        // 5. Tạo QuotaRequest.
        var quotaRequest = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = requesterId,
            ApproverId = approverId.Value,
            QuotaType = StorageQuotaType,
            CurrentQuotaBytes = currentQuotaBytes,
            RequestedAdditionalBytes = request.RequestedAdditionalBytes,
            IsTemporary = request.IsTemporary,
            // M-7: lưu UTC thật (khớp với giá trị validator đã kiểm).
            ExpiresAt = request.ExpiresAt.HasValue ? QuotaRequestConstants.NormalizeToUtc(request.ExpiresAt.Value) : null,
            Reason = request.Reason,
            Status = QuotaRequestStatus.Pending,
            // I-2: khoá UNIQUE cho BR-01 — AnyAsync ở bước 2 không atomic (double-click/2 tab).
            PendingUniquenessKey = QuotaRequest.BuildPendingUniquenessKey(requesterId, StorageQuotaType)
        };

        await _context.QuotaRequests.AddAsync(quotaRequest, cancellationToken);

        // 6. Ghi QuotaHistory (append-only) — chỉ ghi nhận sự kiện tạo request, chưa đổi quota thật.
        var history = new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = requesterId,
            QuotaRequestId = quotaRequest.Id,
            EventType = QuotaHistoryEventType.Created,
            OldQuotaBytes = currentQuotaBytes,
            NewQuotaBytes = currentQuotaBytes,
            Note = $"Tạo yêu cầu tăng quota thêm {request.RequestedAdditionalBytes} byte.",
            OccurredAt = DateTime.UtcNow
        };

        await _context.QuotaHistories.AddAsync(history, cancellationToken);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // I-2: một request Pending cùng loại vừa được tạo đồng thời → UNIQUE(PendingUniquenessKey) chặn.
            // Bỏ entity đang chờ ghi rồi kiểm tra lại: nếu đúng là đã có Pending thì trả lỗi BR-01 như cũ,
            // ngược lại là lỗi DB khác → ném tiếp (không nuốt lỗi).
            _context.ChangeTracker.Clear();
            var pendingNowExists = await _context.QuotaRequests
                .AnyAsync(
                    r => r.RequesterId == requesterId
                         && r.QuotaType == StorageQuotaType
                         && r.Status == QuotaRequestStatus.Pending,
                    cancellationToken);

            if (pendingNowExists)
            {
                return Result<QuotaRequestDto>.Failure(PendingRequestExistsMessage);
            }

            throw;
        }

        // T-27: báo cho TẤT CẢ người có quyền duyệt. Gọi SAU khi SaveChanges thành công (routing đánh giá
        // trên request đã lưu); không có execution strategy retry ở handler này nên không có nguy cơ gửi trùng.
        // Lỗi gửi thông báo không được biến request đã lưu thành phản hồi lỗi.
        try
        {
            var eligibleApprovers = await _approverRouting.GetEligibleApproversAsync(quotaRequest.Id, cancellationToken);
            foreach (var eligible in eligibleApprovers)
            {
                await _quotaNotificationService.NotifyQuotaRequestCreatedAsync(quotaRequest, eligible, requester, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Không gửi được thông báo cho yêu cầu quota {RequestId} đã tạo.", quotaRequest.Id);
        }

        return Result<QuotaRequestDto>.Success(QuotaRequestDto.FromEntity(quotaRequest));
    }
}
