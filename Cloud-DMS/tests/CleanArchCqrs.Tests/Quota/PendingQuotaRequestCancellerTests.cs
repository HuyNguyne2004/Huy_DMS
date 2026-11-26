using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AssignVacantDepartmentLead;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>Tự huỷ request Pending khi người yêu cầu đổi vai trò, chuyển phòng hoặc bị khoá.</summary>
public class PendingQuotaRequestCancellerTests
{
    private static (AppDbContext Ctx, QuotaApprovalTestSeed Seed) Create()
    {
        var ctx = TestDbContextFactory.Create();
        var seed = new QuotaApprovalTestSeed();
        QuotaApprovalTestSeed.Seed(ctx, seed);
        return (ctx, seed);
    }

    private static async Task AssertCancelledAsync(AppDbContext ctx, QuotaRequest request, string reason)
    {
        var reloaded = await ctx.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        reloaded.Status.Should().Be(QuotaRequestStatus.Cancelled);
        reloaded.PendingUniquenessKey.Should().BeNull();
        reloaded.DecidedAt.Should().NotBeNull();
        var history = await ctx.QuotaHistories.AsNoTracking()
            .SingleAsync(h => h.QuotaRequestId == request.Id && h.EventType == QuotaHistoryEventType.Cancelled);
        history.Note.Should().Be($"Tự động huỷ: {reason}");
    }

    [Fact]
    public async Task Cancels_only_pending_requests_of_requester_and_writes_history()
    {
        var (ctx, s) = Create();
        var pending = QuotaApprovalTestSeed.AddPendingRequest(ctx, s.EmployeeId, s.DepartmentAdminId, 1024);
        var approved = QuotaApprovalTestSeed.AddPendingRequest(ctx, s.OtherEmployeeId, s.OtherDepartmentAdminId, 1024);
        approved.Status = QuotaRequestStatus.Approved;
        approved.PendingUniquenessKey = null;
        await ctx.SaveChangesAsync();
        var actor = Guid.NewGuid();

        var cancelled = await new PendingQuotaRequestCanceller(ctx)
            .CancelPendingForRequesterAsync(s.EmployeeId, PendingQuotaCancelReasons.RoleChanged, actor, CancellationToken.None);
        await ctx.SaveChangesAsync();

        cancelled.Select(r => r.Id).Should().ContainSingle().Which.Should().Be(pending.Id);
        await AssertCancelledAsync(ctx, pending, "vai trò của tài khoản đã thay đổi.");
        (await ctx.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == pending.Id)).DecidedByUserId.Should().Be(actor);
        (await ctx.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == approved.Id)).Status
            .Should().Be(QuotaRequestStatus.Approved);
        (await ctx.QuotaHistories.CountAsync(h => h.QuotaRequestId == approved.Id)).Should().Be(0);
    }

    [Fact]
    public async Task Promoting_employee_with_pending_request_to_department_lead_cancels_it()
    {
        var (ctx, s) = Create();
        var request = QuotaApprovalTestSeed.AddPendingRequest(ctx, s.EmployeeId, s.DepartmentAdminId, 1024);
        ctx.Users.Single(u => u.Id == s.DepartmentAdminId).IsActive = false; // phòng khuyết Lead
        ctx.SaveChanges();
        var notifier = new Mock<IQuotaNotificationService>();
        var handler = new AssignVacantDepartmentLeadCommandHandler(
            ctx, Mock.Of<ICurrentUserService>(), Mock.Of<IEmailService>(),
            new PendingQuotaRequestCanceller(ctx), notifier.Object,
            Mock.Of<IDataHandoverEngine>(), Mock.Of<IHandoverPhysicalRelocator>(),
            Mock.Of<IAccountFolderProvisioningService>(), Mock.Of<IQuotaAllocationService>(),
            NullLogger<AssignVacantDepartmentLeadCommandHandler>.Instance);

        var result = await handler.Handle(
            new AssignVacantDepartmentLeadCommand(s.TenantId, s.DepartmentId, TargetUserId: s.EmployeeId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        await AssertCancelledAsync(ctx, request, "vai trò của tài khoản đã thay đổi.");
        notifier.Verify(n => n.NotifyQuotaRequestAutoCancelledAsync(
            It.Is<QuotaRequest>(r => r.Id == request.Id), It.Is<User>(u => u.Id == s.EmployeeId),
            "vai trò của tài khoản đã thay đổi.", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Deactivating_requester_cancels_pending_request()
    {
        var (ctx, s) = Create();
        var request = QuotaApprovalTestSeed.AddPendingRequest(ctx, s.EmployeeId, s.DepartmentAdminId, 1024);
        var actor = Guid.NewGuid();

        var cancelled = await new PendingQuotaRequestCanceller(ctx)
            .CancelPendingForRequesterAsync(s.EmployeeId, PendingQuotaCancelReasons.AccountLocked, actor, CancellationToken.None);
        await ctx.SaveChangesAsync();

        cancelled.Select(r => r.Id).Should().ContainSingle().Which.Should().Be(request.Id);
        await AssertCancelledAsync(ctx, request, "tài khoản đã bị khoá.");
    }

    [Fact]
    public async Task Changing_department_cancels_pending_request()
    {
        var (ctx, s) = Create();
        var request = QuotaApprovalTestSeed.AddPendingRequest(ctx, s.EmployeeId, s.DepartmentAdminId, 1024);
        var actor = Guid.NewGuid();

        var cancelled = await new PendingQuotaRequestCanceller(ctx)
            .CancelPendingForRequesterAsync(s.EmployeeId, PendingQuotaCancelReasons.DepartmentChanged, actor, CancellationToken.None);
        await ctx.SaveChangesAsync();

        cancelled.Select(r => r.Id).Should().ContainSingle().Which.Should().Be(request.Id);
        await AssertCancelledAsync(ctx, request, "tài khoản đã chuyển phòng ban.");
    }
}
