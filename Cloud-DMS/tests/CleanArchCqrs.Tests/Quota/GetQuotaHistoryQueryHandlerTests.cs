using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaHistory;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// T-32: kiểm tra phân quyền server-side của GetQuotaHistoryQuery (US-07) — mỗi vai trò chỉ thấy lịch sử
/// trong phạm vi cho phép, tham số AccountId client gửi KHÔNG được dùng để bypass phạm vi.
/// </summary>
public class GetQuotaHistoryQueryHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();

    private GetQuotaHistoryQueryHandler CreateHandler(Infrastructure.Persistence.AppDbContext context)
        => new(context, _currentUserServiceMock.Object, new QuotaFeatureGate(context, _currentUserServiceMock.Object),
               Mock.Of<IDepartmentAuthority>(m => m.GetInterimDepartmentIdsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()) == Task.FromResult<IReadOnlyList<Guid>>(Array.Empty<Guid>())));

    private sealed class Fixture
    {
        public Tenant TenantA = null!;
        public Tenant TenantB = null!;
        public Department DeptA1 = null!;
        public Department DeptA2 = null!;
        public User TenantAdminA = null!;
        public User DeptAdminA1 = null!;
        public User EmployeeA1 = null!;
        public User EmployeeA2InDeptA2 = null!;
        public User EmployeeB = null!;
    }

    private static Fixture SeedFixture(Infrastructure.Persistence.AppDbContext context)
    {
        var fx = new Fixture
        {
            // T-45: test này không kiểm tra feature flag, bật sẵn để không bị chặn.
            TenantA = new Tenant(Guid.NewGuid(), "Tenant A", "TA", 100L * 1024 * 1024 * 1024) { QuotaRequestFeatureEnabled = true },
            TenantB = new Tenant(Guid.NewGuid(), "Tenant B", "TB", 100L * 1024 * 1024 * 1024) { QuotaRequestFeatureEnabled = true }
        };
        context.Tenants.AddRange(fx.TenantA, fx.TenantB);

        fx.DeptA1 = new Department { Id = Guid.NewGuid(), TenantId = fx.TenantA.Id, Name = "Phong 1", Code = "D1", QuotaBytes = 10L * 1024 * 1024 * 1024, IsActive = true };
        fx.DeptA2 = new Department { Id = Guid.NewGuid(), TenantId = fx.TenantA.Id, Name = "Phong 2", Code = "D2", QuotaBytes = 10L * 1024 * 1024 * 1024, IsActive = true };
        context.Departments.AddRange(fx.DeptA1, fx.DeptA2);

        fx.TenantAdminA = new User { Id = Guid.NewGuid(), Email = "ta@a.com", FirstName = "Tenant", LastName = "AdminA", TenantId = fx.TenantA.Id, IsActive = true };
        fx.DeptAdminA1 = new User { Id = Guid.NewGuid(), Email = "da1@a.com", FirstName = "Dept", LastName = "AdminA1", TenantId = fx.TenantA.Id, DepartmentId = fx.DeptA1.Id, IsActive = true };
        fx.EmployeeA1 = new User { Id = Guid.NewGuid(), Email = "emp1@a.com", FirstName = "Emp", LastName = "A1", TenantId = fx.TenantA.Id, DepartmentId = fx.DeptA1.Id, IsActive = true };
        fx.EmployeeA2InDeptA2 = new User { Id = Guid.NewGuid(), Email = "emp2@a.com", FirstName = "Emp", LastName = "A2", TenantId = fx.TenantA.Id, DepartmentId = fx.DeptA2.Id, IsActive = true };
        fx.EmployeeB = new User { Id = Guid.NewGuid(), Email = "empb@b.com", FirstName = "Emp", LastName = "B", TenantId = fx.TenantB.Id, IsActive = true };

        context.Users.AddRange(fx.TenantAdminA, fx.DeptAdminA1, fx.EmployeeA1, fx.EmployeeA2InDeptA2, fx.EmployeeB);

        // Seed roles for Task 4 privacy filter (TenantAdmin sees DeptAdmin/TenantAdmin rows, hides Employee rows).
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "TA");
        var deptAdminRole   = new Role(Guid.NewGuid(), "DepartmentAdmin", "DA");
        var employeeRole    = new Role(Guid.NewGuid(), "Employee", "E");
        context.Roles.AddRange(tenantAdminRole, deptAdminRole, employeeRole);
        context.UserRoles.AddRange(
            new UserRole(Guid.NewGuid(), fx.TenantAdminA.Id, tenantAdminRole.Id),
            new UserRole(Guid.NewGuid(), fx.DeptAdminA1.Id, deptAdminRole.Id),
            new UserRole(Guid.NewGuid(), fx.EmployeeA1.Id, employeeRole.Id),
            new UserRole(Guid.NewGuid(), fx.EmployeeA2InDeptA2.Id, employeeRole.Id),
            new UserRole(Guid.NewGuid(), fx.EmployeeB.Id, employeeRole.Id));

        // Mỗi account 1 bản ghi QuotaHistory InitialGrant để kiểm tra phạm vi.
        void AddHistory(Guid accountId) => context.QuotaHistories.Add(new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            QuotaRequestId = null,
            EventType = QuotaHistoryEventType.InitialGrant,
            OldQuotaBytes = 0,
            NewQuotaBytes = 1024,
            OccurredAt = DateTime.UtcNow
        });

        AddHistory(fx.TenantAdminA.Id);
        AddHistory(fx.DeptAdminA1.Id);
        AddHistory(fx.EmployeeA1.Id);
        AddHistory(fx.EmployeeA2InDeptA2.Id);
        AddHistory(fx.EmployeeB.Id);

        context.SaveChanges();
        return fx;
    }

    [Fact]
    public async Task Handle_Employee_OnlySeesOwnHistory_EvenWhenRequestingOthersAccountId()
    {
        using var context = TestDbContextFactory.Create();
        var fx = SeedFixture(context);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(fx.EmployeeA1.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var handler = CreateHandler(context);

        // Không truyền AccountId -> chỉ thấy của chính mình.
        var resultOwn = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null), CancellationToken.None);
        resultOwn.IsSuccess.Should().BeTrue();
        resultOwn.Value!.Items.Should().ContainSingle(h => h.AccountId == fx.EmployeeA1.Id);

        // Truyền AccountId của người khác trong cùng phòng ban -> không thấy (rỗng), không bypass được.
        var resultOther = await handler.Handle(
            new GetQuotaHistoryQuery(fx.DeptAdminA1.Id, null, null, null), CancellationToken.None);
        resultOther.IsSuccess.Should().BeTrue();
        resultOther.Value!.Items.Should().BeEmpty();
        resultOther.Value!.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_DepartmentAdmin_SeesOwnDepartment_NotOtherDepartment()
    {
        using var context = TestDbContextFactory.Create();
        var fx = SeedFixture(context);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(fx.DeptAdminA1.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("DepartmentAdmin");
        _currentUserServiceMock.Setup(x => x.DepartmentId).Returns(fx.DeptA1.Id);

        var handler = CreateHandler(context);

        var result = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        var accountIds = result.Value!.Items.Select(i => i.AccountId).ToList();
        accountIds.Should().Contain(fx.DeptAdminA1.Id);
        accountIds.Should().Contain(fx.EmployeeA1.Id);
        accountIds.Should().NotContain(fx.EmployeeA2InDeptA2.Id);
        accountIds.Should().NotContain(fx.EmployeeB.Id);

        // Thử lọc theo AccountId của nhân viên phòng khác -> rỗng.
        var resultOutOfScope = await handler.Handle(
            new GetQuotaHistoryQuery(fx.EmployeeA2InDeptA2.Id, null, null, null), CancellationToken.None);
        resultOutOfScope.Value!.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_TenantAdmin_SeesOwnTenant_NotOtherTenant()
    {
        using var context = TestDbContextFactory.Create();
        var fx = SeedFixture(context);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(fx.TenantAdminA.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("TenantAdmin");
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(fx.TenantA.Id);

        var handler = CreateHandler(context);

        var result = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        var accountIds = result.Value!.Items.Select(i => i.AccountId).ToList();
        accountIds.Should().Contain(fx.TenantAdminA.Id);
        accountIds.Should().Contain(fx.DeptAdminA1.Id);
        // Task 4: Employee rows are hidden from TenantAdmin unless dept is vacant (interim).
        // The mock IDepartmentAuthority returns empty → no vacant depts → employees hidden.
        accountIds.Should().NotContain(fx.EmployeeA1.Id);
        accountIds.Should().NotContain(fx.EmployeeA2InDeptA2.Id);
        accountIds.Should().NotContain(fx.EmployeeB.Id);

        var resultOutOfScope = await handler.Handle(
            new GetQuotaHistoryQuery(fx.EmployeeB.Id, null, null, null), CancellationToken.None);
        resultOutOfScope.Value!.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_SystemAdmin_SeesAllAccounts()
    {
        using var context = TestDbContextFactory.Create();
        var fx = SeedFixture(context);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());
        _currentUserServiceMock.Setup(x => x.Role).Returns("SystemAdmin");

        var handler = CreateHandler(context);

        var result = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null, Page: 1, PageSize: 100), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        result.Value!.TotalCount.Should().Be(5);
    }

    [Fact]
    public async Task Handle_Pagination_ReturnsCorrectPageAndTotalCount()
    {
        using var context = TestDbContextFactory.Create();
        var fx = SeedFixture(context);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());
        _currentUserServiceMock.Setup(x => x.Role).Returns("SystemAdmin");

        var handler = CreateHandler(context);

        var page1 = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null, Page: 1, PageSize: 2), CancellationToken.None);
        page1.Value!.Items.Should().HaveCount(2);
        page1.Value!.TotalCount.Should().Be(5);
        page1.Value!.PageNumber.Should().Be(1);
        page1.Value!.PageSize.Should().Be(2);

        var page3 = await handler.Handle(new GetQuotaHistoryQuery(null, null, null, null, Page: 3, PageSize: 2), CancellationToken.None);
        page3.Value!.Items.Should().HaveCount(1);
    }

    [Fact]
    public async Task Handle_DtoMapping_NullQuotaRequestId_LeavesRequestFieldsNull()
    {
        using var context = TestDbContextFactory.Create();
        var fx = SeedFixture(context);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());
        _currentUserServiceMock.Setup(x => x.Role).Returns("SystemAdmin");

        var handler = CreateHandler(context);
        var result = await handler.Handle(
            new GetQuotaHistoryQuery(fx.EmployeeA1.Id, null, null, null), CancellationToken.None);

        result.Value!.Items.Should().ContainSingle();
        var dto = result.Value!.Items.First();
        dto.QuotaRequestId.Should().BeNull();
        dto.RequesterId.Should().BeNull();
        dto.ApproverId.Should().BeNull();
        dto.Status.Should().BeNull();
    }

    [Fact]
    public async Task Handle_DtoMapping_WithQuotaRequestId_MapsRequestFields()
    {
        using var context = TestDbContextFactory.Create();
        var fx = SeedFixture(context);

        var approver = fx.TenantAdminA;
        var quotaRequest = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = fx.EmployeeA1.Id,
            ApproverId = approver.Id,
            QuotaType = "Storage",
            CurrentQuotaBytes = 1024,
            RequestedAdditionalBytes = 2048,
            ApprovedAdditionalBytes = 2048,
            IsTemporary = false,
            Reason = "Can them dung luong",
            Status = QuotaRequestStatus.Approved,
            DecidedAt = DateTime.UtcNow,
            DecidedByUserId = approver.Id
        };
        context.QuotaRequests.Add(quotaRequest);

        context.QuotaHistories.Add(new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = fx.EmployeeA1.Id,
            QuotaRequestId = quotaRequest.Id,
            EventType = QuotaHistoryEventType.Approved,
            OldQuotaBytes = 1024,
            NewQuotaBytes = 3072,
            OccurredAt = DateTime.UtcNow
        });
        context.SaveChanges();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());
        _currentUserServiceMock.Setup(x => x.Role).Returns("SystemAdmin");

        var handler = CreateHandler(context);
        var result = await handler.Handle(
            new GetQuotaHistoryQuery(null, quotaRequest.Id, null, null), CancellationToken.None);

        result.Value!.Items.Should().ContainSingle();
        var dto = result.Value!.Items.First();
        dto.QuotaRequestId.Should().Be(quotaRequest.Id);
        dto.RequesterId.Should().Be(fx.EmployeeA1.Id);
        dto.ApproverId.Should().Be(approver.Id);
        dto.Status.Should().Be(QuotaRequestStatus.Approved);
        dto.RequestedAdditionalBytes.Should().Be(2048);
        dto.ApprovedAdditionalBytes.Should().Be(2048);
    }
}
