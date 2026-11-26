using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>Xác định target và nguồn cấp quota theo người yêu cầu.</summary>
public class QuotaSourceResolverTests
{
    private const long GB = QuotaApprovalTestSeed.GB;

    private static (AppDbContext Ctx, QuotaApprovalTestSeed Seed, QuotaSourceResolver Resolver) Create()
    {
        var ctx = TestDbContextFactory.Create();
        var seed = new QuotaApprovalTestSeed();
        QuotaApprovalTestSeed.Seed(ctx, seed);
        return (ctx, seed, new QuotaSourceResolver(ctx));
    }

    private static Task<User> LoadAsync(AppDbContext ctx, Guid userId)
        => ctx.Users.Include(u => u.UserRoles).ThenInclude(ur => ur.Role).SingleAsync(u => u.Id == userId);

    [Fact]
    public async Task Employee_target_is_user_and_source_is_department_remaining()
    {
        var (ctx, s, resolver) = Create();
        var result = await resolver.ResolveAsync(await LoadAsync(ctx, s.EmployeeId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetKind.Should().Be(QuotaOwnerKind.User);
        result.Value.TargetId.Should().Be(s.EmployeeId);
        result.Value.TargetCurrentBytes.Should().Be(QuotaApprovalTestSeed.EmployeeQuota);
        result.Value.SourceKind.Should().Be(QuotaOwnerKind.Department);
        result.Value.SourceId.Should().Be(s.DepartmentId);
        result.Value.SourceRemainingBytes.Should().Be(12 * GB);
    }

    [Fact]
    public async Task Department_admin_target_is_department_and_source_is_tenant_remaining()
    {
        var (ctx, s, resolver) = Create();
        var result = await resolver.ResolveAsync(await LoadAsync(ctx, s.DepartmentAdminId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetKind.Should().Be(QuotaOwnerKind.Department);
        result.Value.TargetId.Should().Be(s.DepartmentId);
        result.Value.TargetCurrentBytes.Should().Be(QuotaApprovalTestSeed.DepartmentQuota);
        result.Value.SourceKind.Should().Be(QuotaOwnerKind.Tenant);
        result.Value.SourceId.Should().Be(s.TenantId);
        result.Value.SourceRemainingBytes.Should().Be(82 * GB);
    }

    [Fact]
    public async Task Tenant_admin_target_is_tenant_and_has_no_source()
    {
        var (ctx, s, resolver) = Create();
        var result = await resolver.ResolveAsync(await LoadAsync(ctx, s.TenantAdminId), CancellationToken.None, tracking: false);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetKind.Should().Be(QuotaOwnerKind.Tenant);
        result.Value.TargetId.Should().Be(s.TenantId);
        result.Value.TargetCurrentBytes.Should().Be(QuotaApprovalTestSeed.TenantQuota);
        result.Value.SourceKind.Should().BeNull();
        result.Value.SourceId.Should().BeNull();
        result.Value.SourceRemainingBytes.Should().BeNull();
    }

    [Fact]
    public async Task System_admin_fails()
    {
        var (ctx, s, resolver) = Create();
        var result = await resolver.ResolveAsync(await LoadAsync(ctx, s.SystemAdminId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Không thể tăng quota cho tài khoản SystemAdmin.");
    }

    [Fact]
    public async Task Department_less_employee_fails_with_no_department_message()
    {
        var (ctx, s, resolver) = Create();
        var id = QuotaApprovalTestSeed.AddAccount(ctx, s.TenantId, null, QuotaAccountRoles.Employee);
        var result = await resolver.ResolveAsync(await LoadAsync(ctx, id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Tài khoản của bạn chưa thuộc phòng ban nào nên chưa thể gửi yêu cầu tăng quota.");
    }

    [Fact]
    public async Task Employee_without_user_quota_row_fails()
    {
        var (ctx, s, resolver) = Create();
        var result = await resolver.ResolveAsync(await LoadAsync(ctx, s.OtherEmployeeId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Người yêu cầu chưa được phân bổ hạn mức lưu trữ cá nhân.");
    }

    [Fact]
    public async Task GetRemainingAsync_clamps_overallocated_owner_to_zero()
    {
        var (ctx, s, resolver) = Create();
        var ownerId = Guid.NewGuid();
        var allocId = Guid.NewGuid();
        ctx.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = allocId,
            TenantId = s.TenantId,
            OwnerKind = QuotaOwnerKind.Department,
            OwnerId = ownerId,
            StorageProviderId = s.StorageProviderId,
            RootAllocationId = allocId,
            GrantedBytes = 5 * GB,
            AllocatedToChildrenBytes = 9 * GB,
            CreatedAt = DateTime.UtcNow
        });
        ctx.SaveChanges();

        (await resolver.GetRemainingAsync(QuotaOwnerKind.Department, ownerId, CancellationToken.None)).Should().Be(0);
    }
}
