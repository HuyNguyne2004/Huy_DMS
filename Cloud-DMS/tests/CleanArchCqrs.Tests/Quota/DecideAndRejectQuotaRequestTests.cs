using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Utils;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Queries.GetPendingQuotaRequestsForApprover;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Moq;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using static CleanArchCqrs.Tests.Quota.QuotaApprovalTestSeed;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// T-18 → T-22: truy vấn chờ duyệt, duyệt đủ/một phần, từ chối, kiểm tra theo nguồn cấp (spec §4.3).
/// Routing theo cơ cấu và SystemAdmin bù quota cho tổ chức nằm trong DecideQuotaRoutingAndTopUpTests.cs.
/// Test đồng thời (2 DbContext độc lập) nằm trong QuotaDecisionConcurrencyTests.cs.
/// </summary>
public class DecideAndRejectQuotaRequestTests
{
    private static (AppDbContext Context, QuotaApprovalTestSeed Seed) CreateSeeded()
    {
        var context = TestDbContextFactory.Create();
        var seed = new QuotaApprovalTestSeed();
        QuotaApprovalTestSeed.Seed(context, seed);
        return (context, seed);
    }

    private static ICurrentUserService As(Guid userId)
    {
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(x => x.UserId).Returns(userId);
        return mock.Object;
    }

    // T-27: handler cần IQuotaNotificationService — các test ở đây không kiểm tra notification (đã có
    // test riêng ở QuotaNotificationServiceTests), dùng mock rỗng (loose) để không ném lỗi khi gọi.
    private static IQuotaNotificationService NoopNotification() => new Mock<IQuotaNotificationService>().Object;

    private static Task<Result<QuotaRequestDto>> Decide(AppDbContext context, Guid actorId, Guid requestId, long bytes,
        Guid? storageProviderId = null)
        => Decide(context, actorId, requestId, bytes, NoopNotification(), storageProviderId);

    private static Task<Result<QuotaRequestDto>> Decide(
        AppDbContext context, Guid actorId, Guid requestId, long bytes, IQuotaNotificationService notificationService,
        Guid? storageProviderId = null)
        => new DecideQuotaRequestCommandHandler(
                context, As(actorId), new QuotaApproverRouting(context), new QuotaSourceResolver(context),
                notificationService, new QuotaFeatureGate(context, As(actorId)), new QuotaAllocationService(context),
                new Mock<IExternalFolderService>().Object, new Mock<IStorageServiceFactory>().Object,
                Mock.Of<IQuotaLockMonitor>(),
                NullLogger<DecideQuotaRequestCommandHandler>.Instance)
            .Handle(new DecideQuotaRequestCommand(requestId, bytes, storageProviderId), CancellationToken.None);

    private static Task<Result<QuotaRequestDto>> Reject(AppDbContext context, Guid actorId, Guid requestId, string reason)
        => Reject(context, actorId, requestId, reason, NoopNotification());

    private static Task<Result<QuotaRequestDto>> Reject(
        AppDbContext context, Guid actorId, Guid requestId, string reason, IQuotaNotificationService notificationService)
        => new RejectQuotaRequestCommandHandler(
                context, As(actorId), new QuotaApproverRouting(context), notificationService,
                new QuotaFeatureGate(context, As(actorId)))
            .Handle(new RejectQuotaRequestCommand(requestId, reason), CancellationToken.None);

    private static async Task<QuotaRequest> Reload(AppDbContext context, Guid id)
        => await context.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == id);

    // ---------------- T-18 ----------------

    private static Task<Result<List<PendingQuotaRequestDto>>> Pending(AppDbContext context, Guid viewerId)
        => new GetPendingQuotaRequestsForApproverQueryHandler(
                context, As(viewerId), new QuotaFeatureGate(context, As(viewerId)),
                new QuotaApproverRouting(context), new QuotaSourceResolver(context),
                Mock.Of<IDepartmentAuthority>(m => m.GetInterimDepartmentIdsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()) == Task.FromResult<IReadOnlyList<Guid>>(Array.Empty<Guid>())))
            .Handle(new GetPendingQuotaRequestsForApproverQuery(), default);

    [Fact]
    public async Task PendingForMe_department_admin_sees_employee_request_created_by_tenant_admin()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        AddPendingRequest(context, seed.EmployeeId, seed.TenantAdminId, GB);

        var result = await Pending(context, seed.DepartmentAdminId);

        result.IsSuccess.Should().BeTrue(result.Error);
        var item = result.Value!.Should().ContainSingle().Subject;
        item.RequesterRole.Should().Be("Employee");
        item.RequesterDepartmentName.Should().Be("Phòng IT");
        item.SourceRemainingBytes.Should().Be(12 * GB);
        item.ViewerOwnsSource.Should().BeTrue();
    }

    [Fact]
    public async Task PendingForMe_tenant_admin_sees_vacant_department_employee_request_without_owning_source()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var deptAdmin = await context.Users.SingleAsync(u => u.Id == seed.DepartmentAdminId);
        deptAdmin.IsActive = false;
        await context.SaveChangesAsync();
        AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, GB);

        var result = await Pending(context, seed.TenantAdminId);

        result.IsSuccess.Should().BeTrue(result.Error);
        var item = result.Value!.Should().ContainSingle().Subject;
        item.ViewerOwnsSource.Should().BeFalse();
        item.SourceRemainingBytes.Should().Be(12 * GB);
    }

    [Fact]
    public async Task PendingForMe_system_admin_sees_department_admin_request_after_escalation()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.DepartmentAdminId, seed.TenantAdminId, GB, currentQuotaBytes: DepartmentQuota);
        req.EscalatedForOverdue = true;
        await context.SaveChangesAsync();

        var result = await Pending(context, seed.SystemAdminId);

        result.IsSuccess.Should().BeTrue(result.Error);
        var item = result.Value!.Should().ContainSingle().Subject;
        item.EscalatedForOverdue.Should().BeTrue();
        item.ViewerOwnsSource.Should().BeFalse();
        item.SourceRemainingBytes.Should().Be(82 * GB);
    }

    [Fact]
    public async Task PendingForMe_reports_viewer_pending_request()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        AddPendingRequest(context, seed.EmployeeId, seed.TenantAdminId, GB);
        AddPendingRequest(context, seed.DepartmentAdminId, seed.TenantAdminId, GB, currentQuotaBytes: DepartmentQuota);

        var result = await Pending(context, seed.DepartmentAdminId);

        result.IsSuccess.Should().BeTrue(result.Error);
        result.Value!.Should().NotBeEmpty();
        result.Value.Should().OnlyContain(i => i.ViewerHasPendingRequest);
    }

    [Fact]
    public async Task PendingForMe_returns_empty_for_employee()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        AddPendingRequest(context, seed.OtherEmployeeId, seed.TenantAdminId, GB);

        var result = await Pending(context, seed.EmployeeId);

        result.IsSuccess.Should().BeTrue(result.Error);
        result.Value.Should().BeEmpty();
    }

    // ---------------- T-19 / T-22 ----------------

    [Fact]
    public async Task Decide_FullAmount_Approved_IncreasesRequesterQuota_NoGrantForPermanent_T19()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 2 * GB);

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, 2 * GB);

        result.IsSuccess.Should().BeTrue(result.Error);
        var saved = await Reload(context, req.Id);
        saved.Status.Should().Be(QuotaRequestStatus.Approved);
        saved.ApprovedAdditionalBytes.Should().Be(2 * GB);
        saved.DecidedByUserId.Should().Be(seed.DepartmentAdminId);
        saved.DecidedAt.Should().NotBeNull();
        (await EmployeeQuotaBytesAsync(context, seed.EmployeeId)).Should().Be(EmployeeQuota + 2 * GB);
        (await context.QuotaGrants.CountAsync()).Should().Be(0);

        var history = await context.QuotaHistories.SingleAsync(h => h.QuotaRequestId == req.Id);
        history.EventType.Should().Be(QuotaHistoryEventType.Approved);
        history.AccountId.Should().Be(seed.EmployeeId);
        history.OldQuotaBytes.Should().Be(EmployeeQuota);
        history.NewQuotaBytes.Should().Be(EmployeeQuota + 2 * GB);
    }

    [Fact]
    public async Task Decide_LessThanRequested_PartiallyApproved_IncreasesByApprovedOnly_T22()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 4 * GB);

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, 1 * GB);

        result.IsSuccess.Should().BeTrue(result.Error);
        result.Value!.Status.Should().Be(QuotaRequestStatus.PartiallyApproved);
        (await Reload(context, req.Id)).ApprovedAdditionalBytes.Should().Be(1 * GB);
        (await EmployeeQuotaBytesAsync(context, seed.EmployeeId)).Should().Be(EmployeeQuota + 1 * GB);
        (await context.QuotaHistories.SingleAsync(h => h.QuotaRequestId == req.Id))
            .EventType.Should().Be(QuotaHistoryEventType.PartiallyApproved);
    }

    // ---------------- Tạo folder trên tài khoản lưu trữ mới sau khi duyệt ----------------

    [Fact]
    public async Task Decide_Approved_EnsuresFoldersForRequesterOnItsStorageProviders()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 2 * GB);
        var provisioning = new Mock<IAccountFolderProvisioningService>();

        var result = await new DecideQuotaRequestCommandHandler(
                context, As(seed.DepartmentAdminId), new QuotaApproverRouting(context), new QuotaSourceResolver(context),
                NoopNotification(), new QuotaFeatureGate(context, As(seed.DepartmentAdminId)), new QuotaAllocationService(context),
                new Mock<IExternalFolderService>().Object, new Mock<IStorageServiceFactory>().Object,
                Mock.Of<IQuotaLockMonitor>(), NullLogger<DecideQuotaRequestCommandHandler>.Instance,
                provisioning.Object)
            .Handle(new DecideQuotaRequestCommand(req.Id, 2 * GB, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        provisioning.Verify(p => p.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.User, seed.EmployeeId, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------- T-27: notification sau khi duyệt/từ chối ----------------

    [Fact]
    public async Task Decide_FullAmount_Approved_CallsNotifyQuotaRequestApproved_T27()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 2 * GB);
        var notificationMock = new Mock<IQuotaNotificationService>();

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, 2 * GB, notificationMock.Object);

        result.IsSuccess.Should().BeTrue(result.Error);
        notificationMock.Verify(
            s => s.NotifyQuotaRequestApprovedAsync(
                It.Is<QuotaRequest>(r => r.Id == req.Id && r.Status == QuotaRequestStatus.Approved),
                It.Is<User>(u => u.Id == seed.EmployeeId),
                It.IsAny<CancellationToken>()),
            Times.Once);
        notificationMock.Verify(
            s => s.NotifyQuotaRequestPartiallyApprovedAsync(
                It.IsAny<QuotaRequest>(), It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Decide_LessThanRequested_CallsNotifyQuotaRequestPartiallyApproved_T27()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 4 * GB);
        var notificationMock = new Mock<IQuotaNotificationService>();

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, 1 * GB, notificationMock.Object);

        result.IsSuccess.Should().BeTrue(result.Error);
        notificationMock.Verify(
            s => s.NotifyQuotaRequestPartiallyApprovedAsync(
                It.Is<QuotaRequest>(r => r.Id == req.Id && r.Status == QuotaRequestStatus.PartiallyApproved && r.ApprovedAdditionalBytes == 1 * GB),
                It.Is<User>(u => u.Id == seed.EmployeeId),
                It.IsAny<CancellationToken>()),
            Times.Once);
        notificationMock.Verify(
            s => s.NotifyQuotaRequestApprovedAsync(It.IsAny<QuotaRequest>(), It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Decide_Fails_DoesNotCallAnyNotify_T27()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        // Vượt mức yêu cầu -> Fail trước khi chạm DB.
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 2 * GB);
        var notificationMock = new Mock<IQuotaNotificationService>();

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, 2 * GB + 1, notificationMock.Object);

        result.IsSuccess.Should().BeFalse();
        notificationMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Reject_Success_CallsNotifyQuotaRequestRejected_WithReason_T27()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 2 * GB);
        var notificationMock = new Mock<IQuotaNotificationService>();

        var result = await Reject(context, seed.DepartmentAdminId, req.Id, "Không còn hạn mức.", notificationMock.Object);

        result.IsSuccess.Should().BeTrue(result.Error);
        notificationMock.Verify(
            s => s.NotifyQuotaRequestRejectedAsync(
                It.Is<QuotaRequest>(r => r.Id == req.Id && r.Status == QuotaRequestStatus.Rejected && r.RejectionReason == "Không còn hạn mức."),
                It.Is<User>(u => u.Id == seed.EmployeeId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Reject_Fails_DoesNotCallNotify_T27()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 2 * GB);
        var notificationMock = new Mock<IQuotaNotificationService>();

        // Người không phải approver -> Fail.
        var result = await Reject(context, seed.EmployeeId, req.Id, "Lý do", notificationMock.Object);

        result.IsSuccess.Should().BeFalse();
        notificationMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Decide_TemporaryRequest_CreatesActiveQuotaGrant_T19()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 4 * GB, isTemporary: true);

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, 3 * GB);

        result.IsSuccess.Should().BeTrue(result.Error);
        var grant = await context.QuotaGrants.SingleAsync();
        grant.QuotaRequestId.Should().Be(req.Id);
        grant.AccountId.Should().Be(seed.EmployeeId);
        grant.GrantedBytes.Should().Be(3 * GB);
        grant.ExpiresAt.Should().Be(req.ExpiresAt!.Value);
        grant.Status.Should().Be(QuotaGrantStatus.Active);
        // Final review I-1: grant ghi đúng field đã tăng (UserStorageQuota của Employee).
        grant.TargetKind.Should().Be(QuotaGrantTargetKind.User);
        grant.TargetEntityId.Should().Be(seed.EmployeeId);
    }

    [Fact]
    public async Task Decide_TemporaryRequest_DepartmentAdminRequester_GrantTargetsDepartment_FinalReviewI1()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.DepartmentAdminId, seed.TenantAdminId, 5 * GB,
            isTemporary: true, currentQuotaBytes: DepartmentQuota);

        var result = await Decide(context, seed.TenantAdminId, req.Id, 5 * GB);

        result.IsSuccess.Should().BeTrue(result.Error);
        var grant = await context.QuotaGrants.SingleAsync();
        grant.TargetKind.Should().Be(QuotaGrantTargetKind.Department);
        grant.TargetEntityId.Should().Be(seed.DepartmentId);
    }

    [Fact]
    public async Task Decide_And_Reject_ClearPendingUniquenessKey_FinalReviewI2()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var approved = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 1 * GB);
        approved.PendingUniquenessKey = QuotaRequest.BuildPendingUniquenessKey(seed.EmployeeId, "Storage");
        await context.SaveChangesAsync();

        (await Decide(context, seed.DepartmentAdminId, approved.Id, 1 * GB)).IsSuccess.Should().BeTrue();
        (await context.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == approved.Id)).PendingUniquenessKey.Should().BeNull();

        var rejected = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 1 * GB);
        rejected.PendingUniquenessKey = QuotaRequest.BuildPendingUniquenessKey(seed.EmployeeId, "Storage");
        await context.SaveChangesAsync();

        (await Reject(context, seed.DepartmentAdminId, rejected.Id, "Không đủ")).IsSuccess.Should().BeTrue();
        (await context.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == rejected.Id)).PendingUniquenessKey.Should().BeNull();
    }

    [Fact]
    public async Task Decide_DepartmentAdminRequester_IncreasesDepartmentQuota_BR09()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.DepartmentAdminId, seed.TenantAdminId, 5 * GB, currentQuotaBytes: DepartmentQuota);

        var result = await Decide(context, seed.TenantAdminId, req.Id, 5 * GB);

        result.IsSuccess.Should().BeTrue(result.Error);
        (await context.Departments.AsNoTracking().SingleAsync(d => d.Id == seed.DepartmentId))
            .QuotaBytes.Should().Be(DepartmentQuota + 5 * GB);
        // Không đụng quota người duyệt (tenant) — BR-09.
        (await context.Tenants.AsNoTracking().SingleAsync(t => t.Id == seed.TenantId))
            .StorageQuotaBytes.Should().Be(TenantQuota);
    }

    [Fact]
    public async Task Decide_TenantAdminRequest_BySystemAdmin_LimitedOnlyByProviderCapacity_IncreasesTenantQuota()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        // Yêu cầu của TenantAdmin không có nguồn cấp phía trên: 500 GB > quota tổ chức (100 GB) vẫn duyệt
        // được, giới hạn duy nhất là dung lượng trống của tài khoản lưu trữ được chọn (10 000 GB).
        var req = AddPendingRequest(context, seed.TenantAdminId, seed.SystemAdminId, 500 * GB, currentQuotaBytes: TenantQuota);

        var result = await Decide(context, seed.SystemAdminId, req.Id, 500 * GB, storageProviderId: seed.StorageProviderId);

        result.IsSuccess.Should().BeTrue(result.Error);
        result.Value!.Status.Should().Be(QuotaRequestStatus.Approved);
        (await context.Tenants.AsNoTracking().SingleAsync(t => t.Id == seed.TenantId))
            .StorageQuotaBytes.Should().Be(TenantQuota + 500 * GB);
    }

    // ---------------- T-20 ----------------

    [Fact]
    public async Task Decide_MoreThanRequested_Fails_NothingChanged_T20()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 2 * GB);

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, 2 * GB + 1);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("không được vượt quá mức yêu cầu");
        (await Reload(context, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
        (await EmployeeQuotaBytesAsync(context, seed.EmployeeId)).Should().Be(EmployeeQuota);
        (await context.QuotaHistories.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Decide_MoreThanSourceRemaining_Fails_WithRealRemainingInMessage_T20_E04()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 15 * GB);

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, ExpectedDepartmentAdminRemaining + 1);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("vượt quá quota còn lại của phòng ban");
        result.Error.Should().Contain($"Phòng ban còn: {ByteFormatter.FormatBytes(ExpectedDepartmentAdminRemaining)}.");
        (await Reload(context, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
        (await EmployeeQuotaBytesAsync(context, seed.EmployeeId)).Should().Be(EmployeeQuota);
        (await context.QuotaGrants.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Decide_ExactlyApproverRemaining_Succeeds_T20()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 15 * GB);

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, ExpectedDepartmentAdminRemaining);

        result.IsSuccess.Should().BeTrue(result.Error);
        result.Value!.Status.Should().Be(QuotaRequestStatus.PartiallyApproved);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void DecideValidator_ZeroOrNegative_IsInvalid(long bytes)
    {
        var validation = new DecideQuotaRequestCommandValidator().Validate(new DecideQuotaRequestCommand(Guid.NewGuid(), bytes));
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Decide_NotTheApprover_Fails()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, GB);

        var result = await Decide(context, seed.TenantAdminId, req.Id, GB);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("không có quyền");
        (await Reload(context, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
    }

    [Theory]
    [InlineData(QuotaRequestStatus.Cancelled)]
    [InlineData(QuotaRequestStatus.Approved)]
    [InlineData(QuotaRequestStatus.Rejected)]
    public async Task Decide_NotPending_FailsWithAlreadyDecided(QuotaRequestStatus status)
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, GB);
        req.Status = status;
        await context.SaveChangesAsync();

        var result = await Decide(context, seed.DepartmentAdminId, req.Id, GB);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(QuotaRequestMessages.AlreadyDecided);
        (await EmployeeQuotaBytesAsync(context, seed.EmployeeId)).Should().Be(EmployeeQuota);
    }

    // ---------------- T-21 ----------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectValidator_MissingReason_IsInvalid_BR07(string reason)
    {
        var validation = new RejectQuotaRequestCommandValidator().Validate(new RejectQuotaRequestCommand(Guid.NewGuid(), reason));
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Reject_WithReason_SetsRejected_QuotaUnchanged_T21()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, GB, isTemporary: true);

        var result = await Reject(context, seed.DepartmentAdminId, req.Id, "Phòng ban đang thiếu dung lượng");

        result.IsSuccess.Should().BeTrue(result.Error);
        var saved = await Reload(context, req.Id);
        saved.Status.Should().Be(QuotaRequestStatus.Rejected);
        saved.RejectionReason.Should().Be("Phòng ban đang thiếu dung lượng");
        saved.DecidedByUserId.Should().Be(seed.DepartmentAdminId);
        saved.DecidedAt.Should().NotBeNull();
        saved.ApprovedAdditionalBytes.Should().BeNull();
        (await EmployeeQuotaBytesAsync(context, seed.EmployeeId)).Should().Be(EmployeeQuota);
        (await context.QuotaGrants.CountAsync()).Should().Be(0);
        (await context.QuotaHistories.SingleAsync(h => h.QuotaRequestId == req.Id))
            .EventType.Should().Be(QuotaHistoryEventType.Rejected);
    }

    [Fact]
    public async Task Reject_NotTheApprover_Fails()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, GB);

        var result = await Reject(context, seed.EmployeeId, req.Id, "x");

        result.IsSuccess.Should().BeFalse();
        (await Reload(context, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
    }

    [Fact]
    public async Task Reject_NotPending_FailsWithAlreadyDecided()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var req = AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, GB);
        req.Status = QuotaRequestStatus.Cancelled;
        await context.SaveChangesAsync();

        var result = await Reject(context, seed.DepartmentAdminId, req.Id, "x");

        result.Error.Should().Be(QuotaRequestMessages.AlreadyDecided);
    }

    // ---------------- Nhánh catch DbUpdateConcurrencyException ----------------

    private sealed class ThrowsConcurrencyOnSaveDbContext : AppDbContext
    {
        public ThrowsConcurrencyOnSaveDbContext(DbContextOptions<AppDbContext> options, IDateTimeProvider dt)
            : base(options, dt) { }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => throw new DbUpdateConcurrencyException("Simulated RowVersion conflict.");
    }

    private static (DbContextOptions<AppDbContext> Options, IDateTimeProvider Dt, QuotaApprovalTestSeed Seed, Guid RequestId)
        SeedSharedDatabase()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var dt = Mock.Of<IDateTimeProvider>(d => d.UtcNow == DateTime.UtcNow);
        var seed = new QuotaApprovalTestSeed();
        using var seedContext = new AppDbContext(options, dt);
        QuotaApprovalTestSeed.Seed(seedContext, seed);
        var req = AddPendingRequest(seedContext, seed.EmployeeId, seed.DepartmentAdminId, 2 * GB);
        return (options, dt, seed, req.Id);
    }

    [Fact]
    public async Task Decide_DbUpdateConcurrencyException_ReturnsFailure_NotThrows()
    {
        var (options, dt, seed, requestId) = SeedSharedDatabase();
        using var context = new ThrowsConcurrencyOnSaveDbContext(options, dt);

        Result<QuotaRequestDto>? result = null;
        Func<Task> act = async () => result = await Decide(context, seed.DepartmentAdminId, requestId, GB);

        await act.Should().NotThrowAsync();
        result!.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(QuotaRequestMessages.ConcurrencyConflict);
        using var verify = new AppDbContext(options, dt);
        (await Reload(verify, requestId)).Status.Should().Be(QuotaRequestStatus.Pending);
        (await EmployeeQuotaBytesAsync(verify, seed.EmployeeId)).Should().Be(EmployeeQuota);
    }

    [Fact]
    public async Task Reject_DbUpdateConcurrencyException_ReturnsFailure_NotThrows()
    {
        var (options, dt, seed, requestId) = SeedSharedDatabase();
        using var context = new ThrowsConcurrencyOnSaveDbContext(options, dt);

        var result = await Reject(context, seed.DepartmentAdminId, requestId, "x");

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(QuotaRequestMessages.ConcurrencyConflict);
    }
}
