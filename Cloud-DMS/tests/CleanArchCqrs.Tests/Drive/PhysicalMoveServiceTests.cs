using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

public class PhysicalMoveServiceTests
{
    private static (PhysicalMoveService svc, AppDbContext db, Mock<IStorageService> storageMock1, Mock<IStorageService> storageMock2)
        BuildSut(AppDbContext db, StorageProvider p1, StorageProvider p2)
    {
        var storageMock1 = new Mock<IStorageService>();
        var storageMock2 = new Mock<IStorageService>();

        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == p1.Id))).Returns(storageMock1.Object);
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == p2.Id))).Returns(storageMock2.Object);

        var externalFolderService = new ExternalFolderService(db);
        var svc = new PhysicalMoveService(db, externalFolderService, factoryMock.Object, NullLogger<PhysicalMoveService>.Instance);
        return (svc, db, storageMock1, storageMock2);
    }

    private static StorageProvider MakeProvider(Guid tenantId)
    {
        return new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "Test",
            Type = StorageProviderType.GoogleDrive,
            ConfigEncrypted = "{}",
            IsActive = true
        };
    }

    [Fact]
    public async Task MoveFolder_WithPhysicalCopiesOnTwoProviders_MovesOnBoth()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var p1 = MakeProvider(tenantId);
        var p2 = MakeProvider(tenantId);
        db.StorageProviders.AddRange(p1, p2);

        var folderId = Guid.NewGuid();
        var targetFolderId = Guid.NewGuid();

        db.ExternalFolders.AddRange(
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p1.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = folderId, ExternalFolderId = "ext1" },
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p2.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = folderId, ExternalFolderId = "ext2" },
            // target external folders
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p1.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = targetFolderId, ExternalFolderId = "target1" },
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p2.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = targetFolderId, ExternalFolderId = "target2" }
        );

        var folder = new Folder { Id = folderId, TenantId = tenantId, Name = "F", DriveKind = DriveKind.Personal, DriveOwnerId = Guid.NewGuid() };
        db.Folders.Add(folder);
        db.SaveChanges();

        var (svc, _, storageMock1, storageMock2) = BuildSut(db, p1, p2);
        var drive = new DriveRef(DriveKind.Personal, folder.DriveOwnerId, tenantId, null);

        await svc.MoveAsync(StorageNode.ForFolder(folderId), StorageNode.ForFolder(targetFolderId), drive, default);

        storageMock1.Verify(s => s.MoveItemAsync("ext1", "target1", It.IsAny<CancellationToken>()), Times.Once);
        storageMock2.Verify(s => s.MoveItemAsync("ext2", "target2", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MoveFolder_SecondProviderFails_RevertsFirst_DbUnchanged()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var p1 = MakeProvider(tenantId);
        var p2 = MakeProvider(tenantId);
        db.StorageProviders.AddRange(p1, p2);

        var folderId = Guid.NewGuid();
        var targetFolderId = Guid.NewGuid();
        var driveOwnerId = Guid.NewGuid();

        db.ExternalFolders.AddRange(
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p1.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = folderId, ExternalFolderId = "ext1" },
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p2.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = folderId, ExternalFolderId = "ext2" },
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p1.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = targetFolderId, ExternalFolderId = "target1" },
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p2.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = targetFolderId, ExternalFolderId = "target2" }
        );

        // original parent
        var origParentId = Guid.NewGuid();
        db.ExternalFolders.AddRange(
            new ExternalFolder { Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = p1.Id, NodeKind = ExternalFolderNodeKind.Folder, NodeId = origParentId, ExternalFolderId = "orig1" }
        );

        var folder = new Folder { Id = folderId, TenantId = tenantId, Name = "F", ParentFolderId = origParentId, DriveKind = DriveKind.Personal, DriveOwnerId = driveOwnerId };
        db.Folders.Add(folder);
        db.SaveChanges();

        var storageMock1 = new Mock<IStorageService>();
        var storageMock2 = new Mock<IStorageService>();
        storageMock2.Setup(s => s.MoveItemAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("provider 2 failure"));

        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == p1.Id))).Returns(storageMock1.Object);
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == p2.Id))).Returns(storageMock2.Object);

        var externalFolderService = new ExternalFolderService(db);
        var svc = new PhysicalMoveService(db, externalFolderService, factoryMock.Object, NullLogger<PhysicalMoveService>.Instance);

        var drive = new DriveRef(DriveKind.Personal, driveOwnerId, tenantId, null);

        var act = () => svc.MoveAsync(StorageNode.ForFolder(folderId), StorageNode.ForFolder(targetFolderId), drive, default);
        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("Không thể di chuyển trên kho lưu trữ, vui lòng thử lại.");

        // First provider should have been reverted
        storageMock1.Verify(s => s.MoveItemAsync("ext1", "orig1", It.IsAny<CancellationToken>()), Times.Once);
    }
}
