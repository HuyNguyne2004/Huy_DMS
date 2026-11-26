using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Workers;
using CleanArchCqrs.Tests.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

public class TrashPurgeWorkerTests
{
    private static readonly DateTime Now = new(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static Tenant MakeTenant(Guid id) => new(id, "T", "T", 1_000_000);

    private static User MakeUser(Guid id, Guid tenantId) =>
        new(tenantId, null, $"{id}@test.com", "A", "B", null) { Id = id };

    private static Folder MakeFolder(Guid id, Guid tenantId, bool isDeleted, DateTime? deletedAt, Guid? trashedWithFolderId)
        => new()
        {
            Id = id,
            TenantId = tenantId,
            Name = "folder",
            DriveKind = DriveKind.Personal,
            DriveOwnerId = tenantId,
            IsDeleted = isDeleted,
            DeletedAt = deletedAt,
            TrashedWithFolderId = trashedWithFolderId
        };

    private static FileEntry MakeFile(Guid id, Guid tenantId, Guid ownerId, FileLifecycle lifecycle, DateTime? deletedAt, Guid? trashedWithFolderId)
        => new()
        {
            Id = id,
            TenantId = tenantId,
            OwnerId = ownerId,
            Name = "file.txt",
            StorageKey = "key",
            ContentType = "text/plain",
            SizeBytes = 100,
            Lifecycle = lifecycle,
            IsDeleted = lifecycle == FileLifecycle.Binned,
            DeletedAt = deletedAt,
            TrashedWithFolderId = trashedWithFolderId,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = tenantId
        };

    private record Sut(TrashPurgeWorker Worker, Mock<IDriveTrashService> TrashMock);

    private static Sut BuildSut(Action<Microsoft.EntityFrameworkCore.DbContext> seed)
    {
        var db = TestDbContextFactory.Create();
        seed(db);
        db.SaveChanges();

        var trashMock = new Mock<IDriveTrashService>();

        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(trashMock.Object);

        var provider = services.BuildServiceProvider();

        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(() =>
        {
            var scopeMock = new Mock<IServiceScope>();
            scopeMock.Setup(s => s.ServiceProvider).Returns(provider);
            return scopeMock.Object;
        });

        var worker = new TrashPurgeWorker(scopeFactoryMock.Object, NullLogger<TrashPurgeWorker>.Instance);
        return new Sut(worker, trashMock);
    }

    // -----------------------------------------------------------------------
    //  Tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Process_PurgesTopLevelItemsOlderThan30Days()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        var fileId = Guid.NewGuid();

        // DeletedAt = now − 30 days − 1 minute → must be purged
        var deletedAt = Now.AddDays(-30).AddMinutes(-1);

        var sut = BuildSut(db =>
        {
            var appDb = (CleanArchCqrs.Infrastructure.Persistence.AppDbContext)db;
            appDb.Tenants.Add(MakeTenant(tenantId));
            appDb.Users.Add(MakeUser(userId, tenantId));
            appDb.Folders.Add(MakeFolder(folderId, tenantId, true, deletedAt, null));
            appDb.FileEntries.Add(MakeFile(fileId, tenantId, userId, FileLifecycle.Binned, deletedAt, null));
        });

        var count = await sut.Worker.ProcessAsync(Now, CancellationToken.None);

        Assert.Equal(2, count);
        sut.TrashMock.Verify(s => s.PurgeFolderAsync(folderId, It.IsAny<CancellationToken>()), Times.Once);
        sut.TrashMock.Verify(s => s.PurgeFileAsync(fileId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Process_KeepsItemsYoungerThan30Days()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        var fileId = Guid.NewGuid();

        // DeletedAt = now − 29 days → must NOT be purged
        var deletedAt = Now.AddDays(-29);

        var sut = BuildSut(db =>
        {
            var appDb = (CleanArchCqrs.Infrastructure.Persistence.AppDbContext)db;
            appDb.Tenants.Add(MakeTenant(tenantId));
            appDb.Users.Add(MakeUser(userId, tenantId));
            appDb.Folders.Add(MakeFolder(folderId, tenantId, true, deletedAt, null));
            appDb.FileEntries.Add(MakeFile(fileId, tenantId, userId, FileLifecycle.Binned, deletedAt, null));
        });

        var count = await sut.Worker.ProcessAsync(Now, CancellationToken.None);

        Assert.Equal(0, count);
        sut.TrashMock.Verify(s => s.PurgeFolderAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        sut.TrashMock.Verify(s => s.PurgeFileAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Process_IgnoresItemsTrashedWithFolder()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var parentFolderId = Guid.NewGuid();
        var childFolderId = Guid.NewGuid();
        var childFileId = Guid.NewGuid();

        var deletedAt = Now.AddDays(-31);

        var sut = BuildSut(db =>
        {
            var appDb = (CleanArchCqrs.Infrastructure.Persistence.AppDbContext)db;
            appDb.Tenants.Add(MakeTenant(tenantId));
            appDb.Users.Add(MakeUser(userId, tenantId));
            // top-level trashed folder → should be purged
            appDb.Folders.Add(MakeFolder(parentFolderId, tenantId, true, deletedAt, null));
            // child folder trashed with parent → should be ignored
            appDb.Folders.Add(MakeFolder(childFolderId, tenantId, true, deletedAt, parentFolderId));
            // file trashed with parent folder → should be ignored
            appDb.FileEntries.Add(MakeFile(childFileId, tenantId, userId, FileLifecycle.Binned, deletedAt, parentFolderId));
        });

        var count = await sut.Worker.ProcessAsync(Now, CancellationToken.None);

        Assert.Equal(1, count);
        sut.TrashMock.Verify(s => s.PurgeFolderAsync(parentFolderId, It.IsAny<CancellationToken>()), Times.Once);
        sut.TrashMock.Verify(s => s.PurgeFolderAsync(childFolderId, It.IsAny<CancellationToken>()), Times.Never);
        sut.TrashMock.Verify(s => s.PurgeFileAsync(childFileId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Process_OneFailure_ContinuesWithOthers()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var failingFolderId = Guid.NewGuid();
        var successFolderId = Guid.NewGuid();
        var fileId = Guid.NewGuid();

        var deletedAt = Now.AddDays(-31);

        var sut = BuildSut(db =>
        {
            var appDb = (CleanArchCqrs.Infrastructure.Persistence.AppDbContext)db;
            appDb.Tenants.Add(MakeTenant(tenantId));
            appDb.Users.Add(MakeUser(userId, tenantId));
            appDb.Folders.Add(MakeFolder(failingFolderId, tenantId, true, deletedAt, null));
            appDb.Folders.Add(MakeFolder(successFolderId, tenantId, true, deletedAt, null));
            appDb.FileEntries.Add(MakeFile(fileId, tenantId, userId, FileLifecycle.Binned, deletedAt, null));
        });

        sut.TrashMock
            .Setup(s => s.PurgeFolderAsync(failingFolderId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Storage unavailable"));

        var count = await sut.Worker.ProcessAsync(Now, CancellationToken.None);

        // failingFolder throws → not counted; successFolder + file succeed
        Assert.Equal(2, count);
        sut.TrashMock.Verify(s => s.PurgeFolderAsync(failingFolderId, It.IsAny<CancellationToken>()), Times.Once);
        sut.TrashMock.Verify(s => s.PurgeFolderAsync(successFolderId, It.IsAny<CancellationToken>()), Times.Once);
        sut.TrashMock.Verify(s => s.PurgeFileAsync(fileId, It.IsAny<CancellationToken>()), Times.Once);
    }
}
