using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.Queries.GetShareCandidates;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FileShare = CleanArchCqrs.Domain.Entities.FileShare;

namespace CleanArchCqrs.Tests.Files;

public sealed class ShareCandidateTests
{
    private static IFileAccessContextResolver Resolver(Guid actor, Guid tenant)
    {
        var mock = new Mock<IFileAccessContextResolver>();
        mock.Setup(x => x.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileAccessContext(new(actor, Guid.NewGuid()), tenant));
        return mock.Object;
    }

    [Fact]
    public async Task ReturnsOnlyEligibleAccountsIncludingOtherDepartments()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid();
        User User(string email, Guid? scope = null) => new(scope ?? tenant, Guid.NewGuid(), email, "Test", "User", null);
        var owner = User("alice-owner@example.test");
        var eligible = User("ALICE@example.test");
        var inactive = User("alice-inactive@example.test"); inactive.IsActive = false;
        var foreign = User("alice-foreign@example.test", Guid.NewGuid());
        var admin = User("alice-admin@example.test");
        var existing = User("alice-shared@example.test");
        var role = new Role(Guid.NewGuid(), "TenantAdmin", null);
        var otherRole = new Role(Guid.NewGuid(), "Employee", null);
        db.Users.AddRange(owner, eligible, inactive, foreign, admin, existing);
        db.Roles.AddRange(role, otherRole);
        db.UserRoles.AddRange(new UserRole(Guid.NewGuid(), admin.Id, role.Id), new UserRole(Guid.NewGuid(), admin.Id, otherRole.Id));
        var file = new FileEntry { TenantId = tenant, OwnerId = owner.Id, Name = "test", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file);
        db.FileShares.Add(new FileShare { FileEntryId = file.Id, SharedWithUserId = existing.Id, CanRead = true });
        await db.SaveChangesAsync();

        var result = await new GetShareCandidatesQueryHandler(db, Resolver(owner.Id, tenant)).Handle(new(file.Id, " AliCE "), default);
        Assert.True(result.IsSuccess);
        Assert.Equal(eligible.Id, Assert.Single(result.Value!).Id);
        Assert.NotEqual(owner.DepartmentId, eligible.DepartmentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NonOwnerOrOtherTenantCannotEnumerateAccounts(bool foreignTenant)
    {
        using var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid(); var owner = Guid.NewGuid();
        var file = new FileEntry { TenantId = tenant, OwnerId = owner, Name = "test", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file); await db.SaveChangesAsync();
        var resolver = Resolver(foreignTenant ? owner : Guid.NewGuid(), foreignTenant ? Guid.NewGuid() : tenant);
        var result = await new GetShareCandidatesQueryHandler(db, resolver).Handle(new(file.Id, "a"), default);
        Assert.True(result.IsFailure); Assert.Null(result.Value);
    }

    [Fact]
    public async Task TenantAdminOwnerIsExcludedEvenWithEmployeeRole()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid(); var owner = new User(tenant, null, "owner@example.test", "Owner", "", null);
        var role = new Role(Guid.NewGuid(), "TenantAdmin", null);
        db.Users.Add(owner); db.Roles.Add(role); db.UserRoles.Add(new UserRole(Guid.NewGuid(), owner.Id, role.Id));
        var employee = new Role(Guid.NewGuid(), "Employee", null);
        db.Roles.Add(employee); db.UserRoles.Add(new UserRole(Guid.NewGuid(), owner.Id, employee.Id));
        var file = new FileEntry { TenantId = tenant, OwnerId = owner.Id, Name = "test", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file); await db.SaveChangesAsync();
        var result = await new GetShareCandidatesQueryHandler(db, Resolver(owner.Id, tenant)).Handle(new(file.Id, "a"), default);
        Assert.True(result.IsFailure); Assert.Null(result.Value);
    }

    [Fact]
    public async Task BoundedResultsPreferPrefixAndExpiredSharesBecomeCandidatesAgain()
    {
        using var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid(); var owner = Guid.NewGuid();
        var file = new FileEntry { TenantId = tenant, OwnerId = owner, Name = "test", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file);
        var users = Enumerable.Range(0, 15).Select(i => new User(tenant, null, $"a{i:D2}@example.test", "Test", "", null)).ToArray();
        db.Users.AddRange(users);
        db.Users.Add(new User(tenant, null, "0a@example.test", "Substring", "", null));
        db.FileShares.Add(new FileShare { FileEntryId = file.Id, SharedWithUserId = users[0].Id, CanRead = true, ExpiresAt = DateTime.UtcNow.AddDays(-1) });
        await db.SaveChangesAsync();
        var result = await new GetShareCandidatesQueryHandler(db, Resolver(owner, tenant)).Handle(new(file.Id, "a"), default);
        Assert.Equal(10, result.Value!.Count); Assert.Equal(users[0].Id, result.Value[0].Id);
        Assert.All(result.Value, item => Assert.StartsWith("a", item.Email));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("%_", true)]
    [InlineData(null, true)]
    public async Task EmptyAndLiteralWildcardQueriesDoNotListAllUsers(string? query, bool success)
    {
        using var db = TestDbContextFactory.Create();
        var tenant = Guid.NewGuid(); var owner = Guid.NewGuid();
        var file = new FileEntry { TenantId = tenant, OwnerId = owner, Name = "test", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file); db.Users.Add(new User(tenant, null, "alice@example.test", "Alice", "", null));
        await db.SaveChangesAsync();
        var handler = new GetShareCandidatesQueryHandler(db, Resolver(owner, tenant));
        var result = await handler.Handle(new(file.Id, query), default);
        Assert.Equal(success, result.IsSuccess); Assert.Empty(result.Value!);
        Assert.True((await handler.Handle(new(file.Id, new string('a', 255)), default)).IsFailure);
    }
}
