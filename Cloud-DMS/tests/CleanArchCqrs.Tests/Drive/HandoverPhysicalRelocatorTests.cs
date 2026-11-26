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

public class HandoverPhysicalRelocatorTests
{
    private static StorageProvider MakeProvider(Guid tenantId) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test",
        Type = StorageProviderType.GoogleDrive,
        ConfigEncrypted = "{}",
        IsActive = true
    };

    private static (HandoverPhysicalRelocator svc, Mock<IPhysicalMoveService> moveMock, Mock<IStorageService> storageMock)
        BuildSut(AppDbContext db, StorageProvider provider)
    {
        var storageMock = new Mock<IStorageService>();
        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == provider.Id)))
            .Returns(storageMock.Object);

        var moveMock = new Mock<IPhysicalMoveService>();
        var externalFolderService = new ExternalFolderService(db);

        var svc = new HandoverPhysicalRelocator(
            db,
            moveMock.Object,
            factoryMock.Object,
            externalFolderService,
            NullLogger<HandoverPhysicalRelocator>.Instance);

        return (svc, moveMock, storageMock);
    }

    [Fact]
    public async Task Relocate_AllMovesSucceed_DeletesOldAdminRootAndExternalFolderRow()
    {
        // Arrange
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var oldAdminId = Guid.NewGuid();
        var newAdminId = Guid.NewGuid();
        var handoverFolderId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        var provider = MakeProvider(tenantId);

        db.StorageProviders.Add(provider);

        // ExternalFolder for handover folder (dest for loose files)
        var extHandover = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.Folder, NodeId = handoverFolderId,
            ExternalFolderId = "ext-handover"
        };
        // ExternalFolder UserRoot(OldAdminId) — to be deleted
        var extUserRoot = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = oldAdminId,
            ExternalFolderId = "ext-user-root"
        };
        db.ExternalFolders.AddRange(extHandover, extUserRoot);

        // A loose file on the provider
        var looseFileId = Guid.NewGuid();
        db.FileEntries.Add(new FileEntry
        {
            Id = looseFileId, TenantId = tenantId, StorageProviderId = provider.Id,
            StorageKey = "file-key", Name = "file.txt", SizeBytes = 100
        });

        db.SaveChanges();

        var (svc, moveMock, storageMock) = BuildSut(db, provider);

        // Root folder move succeeds by default (mock returns Task.CompletedTask)

        var request = new HandoverRelocationRequest(
            TenantId: tenantId,
            DepartmentId: deptId,
            OldAdminId: oldAdminId,
            NewAdminId: newAdminId,
            HandoverFolderId: handoverFolderId,
            RootFolderIdsToMove: new List<Guid> { folderId },
            LooseFileIdsToMove: new List<Guid> { looseFileId },
            SharedFileIds: new List<Guid>(),
            DeleteOldAdminRoot: true);

        // Act
        var outcome = await svc.RelocateAsync(request, default);

        // Assert — DeleteFolderAsync called once with ExternalFolderId of UserRoot(OldAdminId)
        storageMock.Verify(
            s => s.DeleteFolderAsync("ext-user-root", It.IsAny<CancellationToken>()),
            Times.Once);

        // ExternalFolder row for UserRoot removed from DB
        var remaining = db.ExternalFolders
            .Where(ef => ef.NodeKind == ExternalFolderNodeKind.UserRoot && ef.NodeId == oldAdminId)
            .ToList();
        remaining.Should().BeEmpty("bản ghi ExternalFolder UserRoot phải được xoá sau khi provider xoá thành công");

        outcome.OldRootDeleted.Should().BeTrue();
        outcome.Failed.Should().Be(0);
    }

    [Fact]
    public async Task Relocate_OneMoveFails_KeepsOldAdminRoot()
    {
        // Arrange
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var oldAdminId = Guid.NewGuid();
        var handoverFolderId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        var provider = MakeProvider(tenantId);
        db.StorageProviders.Add(provider);

        var extUserRoot = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = oldAdminId,
            ExternalFolderId = "ext-user-root"
        };
        db.ExternalFolders.Add(extUserRoot);
        db.SaveChanges();

        var (svc, moveMock, storageMock) = BuildSut(db, provider);

        // Root folder move throws
        moveMock.Setup(m => m.MoveAsync(It.IsAny<StorageNode>(), It.IsAny<StorageNode>(), It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("provider error"));

        var request = new HandoverRelocationRequest(
            TenantId: tenantId,
            DepartmentId: deptId,
            OldAdminId: oldAdminId,
            NewAdminId: null,
            HandoverFolderId: handoverFolderId,
            RootFolderIdsToMove: new List<Guid> { folderId },
            LooseFileIdsToMove: new List<Guid>(),
            SharedFileIds: new List<Guid>(),
            DeleteOldAdminRoot: true);

        // Act
        var outcome = await svc.RelocateAsync(request, default);

        // Assert
        storageMock.Verify(
            s => s.DeleteFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        outcome.Failed.Should().Be(1);
        outcome.OldRootDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task Relocate_DeleteOldRootFalse_NeverDeletes()
    {
        // Arrange
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var oldAdminId = Guid.NewGuid();
        var provider = MakeProvider(tenantId);
        db.StorageProviders.Add(provider);

        var extUserRoot = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = oldAdminId,
            ExternalFolderId = "ext-user-root"
        };
        db.ExternalFolders.Add(extUserRoot);
        db.SaveChanges();

        var (svc, _, storageMock) = BuildSut(db, provider);

        var request = new HandoverRelocationRequest(
            TenantId: tenantId,
            DepartmentId: deptId,
            OldAdminId: oldAdminId,
            NewAdminId: null,
            HandoverFolderId: null,
            RootFolderIdsToMove: new List<Guid>(),
            LooseFileIdsToMove: new List<Guid>(),
            SharedFileIds: new List<Guid>(),
            DeleteOldAdminRoot: false);

        // Act
        var outcome = await svc.RelocateAsync(request, default);

        // Assert
        storageMock.Verify(
            s => s.DeleteFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        outcome.OldRootDeleted.Should().BeFalse();
        outcome.Failed.Should().Be(0);
    }
}
