using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using Moq;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static CleanArchCqrs.Tests.Quota.QuotaApprovalTestSeed;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// Duyệt/từ chối theo cơ cấu tổ chức, kiểm tra theo nguồn cấp, SystemAdmin bù quota cho tổ chức
/// từ tài khoản lưu trữ được chọn và tạo folder tổ chức sau khi commit.
/// </summary>
public class DecideQuotaRoutingAndTopUpTests
{
    private const string SecondProviderName = "Second Provider";

    private sealed class Env : IDisposable
    {
        public AppDbContext Context { get; }
        public QuotaApprovalTestSeed Seed { get; } = new();
        public Guid SecondProviderId { get; } = Guid.NewGuid();
        public Mock<IExternalFolderService> Folders { get; } = new();
        public Mock<IStorageServiceFactory> StorageFactory { get; } = new();

        public Env(long secondProviderCapacity = 50 * GB)
        {
            Context = TestDbContextFactory.Create();
            QuotaApprovalTestSeed.Seed(Context, Seed);
            Context.StorageProviders.Add(new StorageProvider
            {
                Id = SecondProviderId,
                Name = SecondProviderName,
                Type = StorageProviderType.Local,
                ConfigEncrypted = "{}",
                TotalCapacityBytes = secondProviderCapacity,
                UsedCapacityBytes = 0,
                IsActive = true,
                Status = "Connected",
                CreatedAt = DateTime.UtcNow
            });
            Context.SaveChanges();

            StorageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
                .Returns(new Mock<IStorageService>().Object);
            Folders.Setup(f => f.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(),
                    It.IsAny<StorageNode>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync("folder-id");
        }

        public void Dispose() => Context.Dispose();
    }

    private static ICurrentUserService As(Guid userId)
    {
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(x => x.UserId).Returns(userId);
        return mock.Object;
    }

    private static Task<Result<QuotaRequestDto>> Decide(Env env, Guid actorId, Guid requestId, long bytes,
        Guid? storageProviderId = null)
    {
        var ctx = env.Context;
        return new DecideQuotaRequestCommandHandler(
                ctx, As(actorId), new QuotaApproverRouting(ctx), new QuotaSourceResolver(ctx),
                new Mock<IQuotaNotificationService>().Object, new QuotaFeatureGate(ctx, As(actorId)),
                new QuotaAllocationService(ctx), env.Folders.Object, env.StorageFactory.Object,
                Mock.Of<IQuotaLockMonitor>(),
                NullLogger<DecideQuotaRequestCommandHandler>.Instance)
            .Handle(new DecideQuotaRequestCommand(requestId, bytes, storageProviderId), CancellationToken.None);
    }

    private static Task<Result<QuotaRequestDto>> Reject(Env env, Guid actorId, Guid requestId, string reason)
    {
        var ctx = env.Context;
        return new RejectQuotaRequestCommandHandler(
                ctx, As(actorId), new QuotaApproverRouting(ctx), new Mock<IQuotaNotificationService>().Object,
                new QuotaFeatureGate(ctx, As(actorId)))
            .Handle(new RejectQuotaRequestCommand(requestId, reason), CancellationToken.None);
    }

    private static async Task<QuotaRequest> Reload(Env env, Guid id)
        => await env.Context.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == id);

    private static Task<List<QuotaAllocation>> Allocations(Env env, QuotaOwnerKind kind, Guid ownerId)
        => env.Context.QuotaAllocations.AsNoTracking()
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId).ToListAsync();

    /// <summary>Yêu cầu của DepartmentAdmin đã leo thang để SystemAdmin được duyệt hộ.</summary>
    private static async Task<QuotaRequest> EscalatedDepartmentRequest(Env env, long bytes, bool isTemporary = false)
    {
        var req = AddPendingRequest(env.Context, env.Seed.DepartmentAdminId, env.Seed.TenantAdminId, bytes,
            isTemporary, currentQuotaBytes: DepartmentQuota);
        req.EscalatedForOverdue = true;
        await env.Context.SaveChangesAsync();
        return req;
    }

    private void VerifyFolderNeverEnsured(Env env)
        => env.Folders.Verify(f => f.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(),
            It.IsAny<StorageNode>(), It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task Department_admin_approves_employee_request_created_by_tenant_admin()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = AddPendingRequest(env.Context, s.EmployeeId, s.TenantAdminId, 2 * GB);

        var result = await Decide(env, s.DepartmentAdminId, req.Id, 2 * GB);

        result.IsSuccess.Should().BeTrue(result.Error);
        (await EmployeeQuotaBytesAsync(env.Context, s.EmployeeId)).Should().Be(EmployeeQuota + 2 * GB);
        (await Reload(env, req.Id)).DecidedByUserId.Should().Be(s.DepartmentAdminId);
    }

    [Fact]
    public async Task Tenant_admin_approves_vacant_department_request_and_quota_comes_from_department()
    {
        using var env = new Env();
        var s = env.Seed;
        var head = await env.Context.Users.SingleAsync(u => u.Id == s.DepartmentAdminId);
        head.IsActive = false;
        await env.Context.SaveChangesAsync();
        var req = AddPendingRequest(env.Context, s.EmployeeId, s.DepartmentAdminId, 2 * GB);

        var result = await Decide(env, s.TenantAdminId, req.Id, 2 * GB);

        result.IsSuccess.Should().BeTrue(result.Error);
        (await EmployeeQuotaBytesAsync(env.Context, s.EmployeeId)).Should().Be(EmployeeQuota + 2 * GB);
        var dept = (await Allocations(env, QuotaOwnerKind.Department, s.DepartmentId)).Single();
        dept.AllocatedToChildrenBytes.Should().Be(8 * GB + 2 * GB);
        dept.GrantedBytes.Should().Be(DepartmentQuota);
        var tenant = (await Allocations(env, QuotaOwnerKind.Tenant, s.TenantId)).Single();
        tenant.GrantedBytes.Should().Be(TenantQuota);
        tenant.AllocatedToChildrenBytes.Should().Be(18 * GB);
    }

    [Fact]
    public async Task Department_admin_cannot_approve_over_department_remaining()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = AddPendingRequest(env.Context, s.EmployeeId, s.DepartmentAdminId, 13 * GB);

        var result = await Decide(env, s.DepartmentAdminId, req.Id, 13 * GB);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Phòng ban còn");
        result.Error.Should().Contain("vượt quá quota còn lại của phòng ban");
        (await Reload(env, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
        (await EmployeeQuotaBytesAsync(env.Context, s.EmployeeId)).Should().Be(EmployeeQuota);
    }

    [Fact]
    public async Task Other_department_admin_cannot_decide_or_reject()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = AddPendingRequest(env.Context, s.EmployeeId, s.DepartmentAdminId, GB);

        var decide = await Decide(env, s.OtherDepartmentAdminId, req.Id, GB);
        var reject = await Reject(env, s.OtherDepartmentAdminId, req.Id, "Không");

        decide.IsSuccess.Should().BeFalse();
        decide.Error.Should().Be("Bạn không có quyền xử lý yêu cầu này.");
        reject.IsSuccess.Should().BeFalse();
        reject.Error.Should().Be("Bạn không có quyền xử lý yêu cầu này.");
        (await Reload(env, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
    }

    [Fact]
    public async Task Other_tenant_admin_cannot_decide_or_reject_department_admin_request()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = AddPendingRequest(env.Context, s.DepartmentAdminId, s.TenantAdminId, GB, currentQuotaBytes: DepartmentQuota);

        var decide = await Decide(env, s.OtherTenantAdminId, req.Id, GB);
        var reject = await Reject(env, s.OtherTenantAdminId, req.Id, "Không");

        decide.IsSuccess.Should().BeFalse();
        decide.Error.Should().Be("Bạn không có quyền xử lý yêu cầu này.");
        reject.IsSuccess.Should().BeFalse();
        reject.Error.Should().Be("Bạn không có quyền xử lý yêu cầu này.");
        (await Reload(env, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
        (await env.Context.Departments.AsNoTracking().SingleAsync(d => d.Id == s.DepartmentId))
            .QuotaBytes.Should().Be(DepartmentQuota);
    }

    [Fact]
    public async Task Other_tenant_admin_cannot_decide_or_reject_vacant_department_employee_request()
    {
        using var env = new Env();
        var s = env.Seed;
        var head = await env.Context.Users.SingleAsync(u => u.Id == s.DepartmentAdminId);
        head.IsActive = false;
        await env.Context.SaveChangesAsync();
        var req = AddPendingRequest(env.Context, s.EmployeeId, s.DepartmentAdminId, GB);

        var decide = await Decide(env, s.OtherTenantAdminId, req.Id, GB);
        var reject = await Reject(env, s.OtherTenantAdminId, req.Id, "Không");

        decide.IsSuccess.Should().BeFalse();
        decide.Error.Should().Be("Bạn không có quyền xử lý yêu cầu này.");
        reject.IsSuccess.Should().BeFalse();
        reject.Error.Should().Be("Bạn không có quyền xử lý yêu cầu này.");
        (await Reload(env, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
        (await EmployeeQuotaBytesAsync(env.Context, s.EmployeeId)).Should().Be(EmployeeQuota);
    }

    [Fact]
    public async Task Second_approver_after_escalation_gets_already_decided()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = AddPendingRequest(env.Context, s.EmployeeId, s.DepartmentAdminId, 2 * GB);
        req.EscalatedForOverdue = true;
        await env.Context.SaveChangesAsync();

        var first = await Decide(env, s.DepartmentAdminId, req.Id, 2 * GB);
        var second = await Decide(env, s.TenantAdminId, req.Id, 2 * GB);

        first.IsSuccess.Should().BeTrue(first.Error);
        second.IsSuccess.Should().BeFalse();
        second.Error.Should().Be(QuotaRequestMessages.AlreadyDecided);
        (await EmployeeQuotaBytesAsync(env.Context, s.EmployeeId)).Should().Be(EmployeeQuota + 2 * GB);
        (await Reload(env, req.Id)).DecidedByUserId.Should().Be(s.DepartmentAdminId);
    }

    [Fact]
    public async Task System_admin_tops_up_tenant_from_chosen_provider_then_grants_department()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = await EscalatedDepartmentRequest(env, 90 * GB);

        var result = await Decide(env, s.SystemAdminId, req.Id, 90 * GB, env.SecondProviderId);

        result.IsSuccess.Should().BeTrue(result.Error);
        (await env.Context.Tenants.AsNoTracking().SingleAsync(t => t.Id == s.TenantId))
            .StorageQuotaBytes.Should().Be(108 * GB);
        var tenantParts = await Allocations(env, QuotaOwnerKind.Tenant, s.TenantId);
        tenantParts.Sum(a => a.GrantedBytes).Should().Be(108 * GB);
        var tenantOnSecond = tenantParts.Single(a => a.StorageProviderId == env.SecondProviderId);
        tenantOnSecond.GrantedBytes.Should().Be(8 * GB);

        (await env.Context.Departments.AsNoTracking().SingleAsync(d => d.Id == s.DepartmentId))
            .QuotaBytes.Should().Be(110 * GB);
        var deptParts = await Allocations(env, QuotaOwnerKind.Department, s.DepartmentId);
        deptParts.Sum(a => a.GrantedBytes).Should().Be(110 * GB);
        var deptOnSecond = deptParts.Single(a => a.StorageProviderId == env.SecondProviderId);
        deptOnSecond.ParentAllocationId.Should().Be(tenantOnSecond.Id);
        deptOnSecond.GrantedBytes.Should().Be(8 * GB);
        deptParts.Single(a => a.StorageProviderId == s.StorageProviderId)
            .GrantedBytes.Should().Be(DepartmentQuota + 82 * GB);

        var histories = await env.Context.QuotaHistories.AsNoTracking()
            .Where(h => h.QuotaRequestId == req.Id).ToListAsync();
        histories.Should().HaveCount(2);
        var topUp = histories.Single(h => h.OldQuotaBytes == TenantQuota);
        topUp.EventType.Should().Be(QuotaHistoryEventType.Approved);
        topUp.AccountId.Should().Be(s.DepartmentAdminId);
        topUp.NewQuotaBytes.Should().Be(108 * GB);
        topUp.Note.Should().Be(
            $"Bù {8 * GB} byte cho tổ chức từ tài khoản lưu trữ do System admin chọn để duyệt yêu cầu.");
        topUp.Note.Should().NotContain(SecondProviderName);

        env.Folders.Verify(f => f.EnsureFolderAsync(
            It.Is<StorageProvider>(p => p.Id == env.SecondProviderId), It.IsAny<IStorageService>(),
            new StorageNode(ExternalFolderNodeKind.Tenant, s.TenantId), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task System_admin_top_up_requires_provider_when_tenant_is_short()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = await EscalatedDepartmentRequest(env, 90 * GB);

        var result = await Decide(env, s.SystemAdminId, req.Id, 90 * GB);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Vui lòng chọn tài khoản lưu trữ để bù phần thiếu");
        result.Error.Should().StartWith("Tổ chức chỉ còn");
        (await Reload(env, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
        (await env.Context.Departments.AsNoTracking().SingleAsync(d => d.Id == s.DepartmentId))
            .QuotaBytes.Should().Be(DepartmentQuota);
        VerifyFolderNeverEnsured(env);
    }

    [Fact]
    public async Task System_admin_top_up_with_insufficient_provider_capacity_rolls_back()
    {
        using var env = new Env(secondProviderCapacity: 5 * GB);
        var s = env.Seed;
        var req = await EscalatedDepartmentRequest(env, 90 * GB);
        var allocationCountBefore = await env.Context.QuotaAllocations.CountAsync();

        var result = await Decide(env, s.SystemAdminId, req.Id, 90 * GB, env.SecondProviderId);

        result.IsSuccess.Should().BeFalse();
        (await env.Context.Tenants.AsNoTracking().SingleAsync(t => t.Id == s.TenantId))
            .StorageQuotaBytes.Should().Be(TenantQuota);
        (await env.Context.Departments.AsNoTracking().SingleAsync(d => d.Id == s.DepartmentId))
            .QuotaBytes.Should().Be(DepartmentQuota);
        (await env.Context.QuotaAllocations.CountAsync()).Should().Be(allocationCountBefore);
        (await Allocations(env, QuotaOwnerKind.Tenant, s.TenantId)).Single().GrantedBytes.Should().Be(TenantQuota);
        (await Allocations(env, QuotaOwnerKind.Department, s.DepartmentId)).Single().GrantedBytes.Should().Be(DepartmentQuota);
        (await Reload(env, req.Id)).Status.Should().Be(QuotaRequestStatus.Pending);
        (await env.Context.QuotaHistories.CountAsync(h => h.QuotaRequestId == req.Id)).Should().Be(0);
        VerifyFolderNeverEnsured(env);
    }

    [Fact]
    public async Task System_admin_does_not_top_up_when_tenant_has_enough()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = await EscalatedDepartmentRequest(env, 10 * GB);

        var result = await Decide(env, s.SystemAdminId, req.Id, 10 * GB);

        result.IsSuccess.Should().BeTrue(result.Error);
        var tenantParts = await Allocations(env, QuotaOwnerKind.Tenant, s.TenantId);
        tenantParts.Should().ContainSingle();
        tenantParts.Single().GrantedBytes.Should().Be(TenantQuota);
        (await env.Context.Tenants.AsNoTracking().SingleAsync(t => t.Id == s.TenantId))
            .StorageQuotaBytes.Should().Be(TenantQuota);
        (await env.Context.Departments.AsNoTracking().SingleAsync(d => d.Id == s.DepartmentId))
            .QuotaBytes.Should().Be(DepartmentQuota + 10 * GB);
        (await env.Context.QuotaHistories.CountAsync(h => h.QuotaRequestId == req.Id)).Should().Be(1);
        VerifyFolderNeverEnsured(env);
    }

    [Fact]
    public async Task Temporary_department_request_with_top_up_records_grant_only_for_department()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = await EscalatedDepartmentRequest(env, 90 * GB, isTemporary: true);

        var result = await Decide(env, s.SystemAdminId, req.Id, 90 * GB, env.SecondProviderId);

        result.IsSuccess.Should().BeTrue(result.Error);
        var grant = await env.Context.QuotaGrants.AsNoTracking().SingleAsync();
        grant.TargetKind.Should().Be(QuotaGrantTargetKind.Department);
        grant.TargetEntityId.Should().Be(s.DepartmentId);
        grant.GrantedBytes.Should().Be(90 * GB);
    }

    [Fact]
    public async Task Approving_tenant_admin_request_on_new_provider_ensures_tenant_folder()
    {
        using var env = new Env();
        var s = env.Seed;
        var req = AddPendingRequest(env.Context, s.TenantAdminId, s.SystemAdminId, 10 * GB, currentQuotaBytes: TenantQuota);

        var result = await Decide(env, s.SystemAdminId, req.Id, 10 * GB, env.SecondProviderId);

        result.IsSuccess.Should().BeTrue(result.Error);
        (await env.Context.Tenants.AsNoTracking().SingleAsync(t => t.Id == s.TenantId))
            .StorageQuotaBytes.Should().Be(TenantQuota + 10 * GB);
        env.Folders.Verify(f => f.EnsureFolderAsync(
            It.Is<StorageProvider>(p => p.Id == env.SecondProviderId), It.IsAny<IStorageService>(),
            new StorageNode(ExternalFolderNodeKind.Tenant, s.TenantId), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Folder_creation_failure_does_not_fail_approval()
    {
        using var env = new Env();
        var s = env.Seed;
        env.Folders.Setup(f => f.EnsureFolderAsync(It.IsAny<StorageProvider>(), It.IsAny<IStorageService>(),
                It.IsAny<StorageNode>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Provider offline"));
        var req = AddPendingRequest(env.Context, s.TenantAdminId, s.SystemAdminId, 10 * GB, currentQuotaBytes: TenantQuota);

        var result = await Decide(env, s.SystemAdminId, req.Id, 10 * GB, env.SecondProviderId);

        result.IsSuccess.Should().BeTrue(result.Error);
        (await Reload(env, req.Id)).Status.Should().Be(QuotaRequestStatus.Approved);
        (await env.Context.Tenants.AsNoTracking().SingleAsync(t => t.Id == s.TenantId))
            .StorageQuotaBytes.Should().Be(TenantQuota + 10 * GB);
    }
}
