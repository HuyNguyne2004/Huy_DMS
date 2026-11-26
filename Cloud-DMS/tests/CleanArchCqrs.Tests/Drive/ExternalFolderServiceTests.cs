using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Drive;

public class ExternalFolderServiceTests : IDisposable
{
    private readonly AppDbContext _ctx = TestDbContextFactory.Create();

    public void Dispose() => _ctx.Dispose();

    private ExternalFolderService CreateSvc() => new(_ctx);

    private StorageProvider SeedProvider(string? rootId = "root-1")
    {
        var p = new StorageProvider("P", StorageProviderType.GoogleDrive, "enc", 100L << 30, 0, rootId);
        _ctx.StorageProviders.Add(p);
        _ctx.SaveChanges();
        return p;
    }

    private Tenant SeedTenant(string code = "ACME")
    {
        var t = new Tenant(Guid.NewGuid(), $"{code} Corp", code, 10L << 30);
        _ctx.Tenants.Add(t);
        _ctx.SaveChanges();
        return t;
    }

    private Department SeedDepartment(Tenant tenant, string code = "IT")
    {
        var d = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Tenant = tenant,
            Name = "Dept " + code,
            Code = code,
            IsActive = true
        };
        _ctx.Departments.Add(d);
        _ctx.SaveChanges();
        return d;
    }

    private User SeedUser(Tenant tenant, Department dept)
    {
        var u = new User
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Tenant = tenant,
            DepartmentId = dept.Id,
            Department = dept,
            Email = $"{Guid.NewGuid():N}@x.com",
            FirstName = "A",
            LastName = "B"
        };
        _ctx.Users.Add(u);
        _ctx.SaveChanges();
        return u;
    }

    private Mock<IStorageService> StorageMock(params (string name, string? parent, string id)[] returns)
    {
        var m = new Mock<IStorageService>(MockBehavior.Strict);
        foreach (var (name, parent, id) in returns)
            m.Setup(s => s.CreateFolderAsync(name, parent, It.IsAny<CancellationToken>())).ReturnsAsync(id);
        return m;
    }

    // ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task EnsureFolder_UserRoot_CreatesTenantDeptUserChain_UnderProviderRoot()
    {
        var provider = SeedProvider("root-1");
        var tenant = SeedTenant("ACME");
        var dept = SeedDepartment(tenant, "IT");
        var user = SeedUser(tenant, dept);

        var storage = StorageMock(
            ("ACME", "root-1", "tId"),
            ("ACME-IT", "tId", "dId"),
            ($"ACME-IT-{user.Id:N}", "dId", "uId"));

        var svc = CreateSvc();
        var result = await svc.EnsureFolderAsync(provider, storage.Object,
            StorageNode.DriveRoot(DriveKind.Personal, user.Id), CancellationToken.None);

        result.Should().Be("uId");
        var rows = await _ctx.ExternalFolders.ToListAsync();
        rows.Should().HaveCount(3);
        rows.Should().Contain(r => r.NodeKind == ExternalFolderNodeKind.Tenant && r.ExternalFolderId == "tId");
        rows.Should().Contain(r => r.NodeKind == ExternalFolderNodeKind.Department && r.ExternalFolderId == "dId");
        rows.Should().Contain(r => r.NodeKind == ExternalFolderNodeKind.UserRoot && r.ExternalFolderId == "uId");
    }

    [Fact]
    public async Task EnsureFolder_SecondCall_UsesSavedMappings_NoProviderCalls()
    {
        var provider = SeedProvider("root-1");
        var tenant = SeedTenant("ACME");
        var dept = SeedDepartment(tenant, "IT");
        var user = SeedUser(tenant, dept);

        var storage = StorageMock(
            ("ACME", "root-1", "tId"),
            ("ACME-IT", "tId", "dId"),
            ($"ACME-IT-{user.Id:N}", "dId", "uId"));

        var svc = CreateSvc();
        await svc.EnsureFolderAsync(provider, storage.Object,
            StorageNode.DriveRoot(DriveKind.Personal, user.Id), CancellationToken.None);

        // Second call — should not call CreateFolderAsync again
        var noCallStorage = new Mock<IStorageService>(MockBehavior.Strict); // strict: any call = fail
        var result2 = await svc.EnsureFolderAsync(provider, noCallStorage.Object,
            StorageNode.DriveRoot(DriveKind.Personal, user.Id), CancellationToken.None);

        result2.Should().Be("uId");
    }

    [Fact]
    public async Task EnsureFolder_NestedUserFolder_UsesFolderIdAsPhysicalName()
    {
        var provider = SeedProvider("root-1");
        var tenant = SeedTenant("ACME");
        var dept = SeedDepartment(tenant, "IT");
        var user = SeedUser(tenant, dept);

        // Seed existing user-root mapping so we skip those layers
        var userRootPhysId = "uRoot";
        _ctx.ExternalFolders.AddRange(
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id, NodeKind = ExternalFolderNodeKind.Tenant, NodeId = tenant.Id, ExternalFolderId = "tId" },
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id, NodeKind = ExternalFolderNodeKind.Department, NodeId = dept.Id, ExternalFolderId = "dId" },
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id, NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = user.Id, ExternalFolderId = userRootPhysId }
        );
        await _ctx.SaveChangesAsync();

        var folderId = Guid.NewGuid();
        var folder = new Folder
        {
            Id = folderId,
            TenantId = tenant.Id,
            ParentFolderId = null,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = user.Id,
            Name = "My Folder"
        };
        _ctx.Folders.Add(folder);
        await _ctx.SaveChangesAsync();

        var storage = new Mock<IStorageService>();
        storage.Setup(s => s.CreateFolderAsync(folderId.ToString("N"), userRootPhysId, It.IsAny<CancellationToken>()))
               .ReturnsAsync("physFolder");

        var svc = CreateSvc();
        var result = await svc.EnsureFolderAsync(provider, storage.Object, StorageNode.ForFolder(folderId), CancellationToken.None);

        result.Should().Be("physFolder");
        storage.Verify(s => s.CreateFolderAsync(folderId.ToString("N"), userRootPhysId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EnsureFolder_SharedRoot_NamedTDShared()
    {
        var provider = SeedProvider("root-1");
        var tenant = SeedTenant("ACME");
        var dept = SeedDepartment(tenant, "IT");

        var storage = StorageMock(
            ("ACME", "root-1", "tId"),
            ("ACME-IT", "tId", "dId"),
            ("ACME-IT-shared", "dId", "sharedId"));

        var svc = CreateSvc();
        var result = await svc.EnsureFolderAsync(provider, storage.Object,
            StorageNode.DriveRoot(DriveKind.DepartmentShared, dept.Id), CancellationToken.None);

        result.Should().Be("sharedId");
        var rows = await _ctx.ExternalFolders.ToListAsync();
        rows.Should().Contain(r => r.NodeKind == ExternalFolderNodeKind.DepartmentSharedRoot && r.ExternalFolderId == "sharedId");
    }

    [Fact]
    public async Task EnsureFolder_FailureMidway_KeepsCreatedMappings()
    {
        var provider = SeedProvider("root-1");
        var tenant = SeedTenant("ACME");
        var dept = SeedDepartment(tenant, "IT");
        var user = SeedUser(tenant, dept);

        var storage = new Mock<IStorageService>();
        storage.Setup(s => s.CreateFolderAsync("ACME", "root-1", It.IsAny<CancellationToken>())).ReturnsAsync("tId");
        storage.Setup(s => s.CreateFolderAsync("ACME-IT", "tId", It.IsAny<CancellationToken>())).ReturnsAsync("dId");
        // UserRoot call throws
        storage.Setup(s => s.CreateFolderAsync($"ACME-IT-{user.Id:N}", "dId", It.IsAny<CancellationToken>()))
               .ThrowsAsync(new HttpRequestException("Drive API down"));

        var svc = CreateSvc();
        var act = async () => await svc.EnsureFolderAsync(provider, storage.Object,
            StorageNode.DriveRoot(DriveKind.Personal, user.Id), CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();

        // Tenant and Department rows should have been persisted (2 rows)
        var rows = await _ctx.ExternalFolders.ToListAsync();
        rows.Should().HaveCount(2);
        rows.Should().Contain(r => r.NodeKind == ExternalFolderNodeKind.Tenant);
        rows.Should().Contain(r => r.NodeKind == ExternalFolderNodeKind.Department);
    }

    [Fact]
    public async Task EnsureFolder_DifferentProviders_KeepSeparateMappings()
    {
        var p1 = SeedProvider("root-1");
        var p2 = SeedProvider("root-2");
        var tenant = SeedTenant("ACME");

        var storage1 = StorageMock(("ACME", "root-1", "t1"));
        var storage2 = StorageMock(("ACME", "root-2", "t2"));

        var svc = CreateSvc();
        var r1 = await svc.EnsureFolderAsync(p1, storage1.Object,
            new StorageNode(ExternalFolderNodeKind.Tenant, tenant.Id), CancellationToken.None);
        var r2 = await svc.EnsureFolderAsync(p2, storage2.Object,
            new StorageNode(ExternalFolderNodeKind.Tenant, tenant.Id), CancellationToken.None);

        r1.Should().Be("t1");
        r2.Should().Be("t2");

        var rows = await _ctx.ExternalFolders.ToListAsync();
        rows.Should().HaveCount(2);
        rows.Should().Contain(r => r.StorageProviderId == p1.Id && r.ExternalFolderId == "t1");
        rows.Should().Contain(r => r.StorageProviderId == p2.Id && r.ExternalFolderId == "t2");
    }
}
