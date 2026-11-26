using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Drive.Commands.ConfirmHandoverReceipt;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

public class ConfirmHandoverReceiptTests
{
    private static User MakeUser(Guid id, Guid tenantId, string roleName = "DepartmentAdmin")
    {
        var user = new User(tenantId, null, $"{id}@test.com", "A", "B", null) { Id = id };
        var role = new Role(Guid.NewGuid(), roleName, null);
        var userRole = new UserRole(Guid.NewGuid(), id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        return user;
    }

    private static (
        ConfirmHandoverReceiptCommandHandler handler,
        AppDbContext db,
        Guid userId,
        Guid tenantId,
        Mock<IPhysicalMoveService> physicalMoveMock,
        Mock<IStorageServiceFactory> storageFactoryMock)
        BuildSut(string roleName = "DepartmentAdmin")
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, roleName);
        db.Users.Add(user);
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccessService = new DriveAccessService(currentUserMock.Object, db, new Mock<IDepartmentAuthority>().Object);

        var physicalMoveMock = new Mock<IPhysicalMoveService>();
        physicalMoveMock
            .Setup(s => s.MoveAsync(
                It.IsAny<StorageNode>(),
                It.IsAny<StorageNode?>(),
                It.IsAny<DriveRef>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var storageServiceMock = new Mock<IStorageService>();
        storageServiceMock
            .Setup(s => s.DeleteFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var storageFactoryMock = new Mock<IStorageServiceFactory>();
        storageFactoryMock
            .Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageServiceMock.Object);

        var handler = new ConfirmHandoverReceiptCommandHandler(
            db,
            driveAccessService,
            physicalMoveMock.Object,
            storageFactoryMock.Object,
            currentUserMock.Object,
            NullLogger<ConfirmHandoverReceiptCommandHandler>.Instance);

        return (handler, db, userId, tenantId, physicalMoveMock, storageFactoryMock);
    }

    // -----------------------------------------------------------------------
    // Happy path: moves children, deletes handover folder, writes audit
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Confirm_MovesDirectChildrenToRoot_DeletesHandoverFolder_WritesAudit()
    {
        var (handler, db, userId, tenantId, physicalMoveMock, _) = BuildSut();

        // Set up handover folder with 2 direct children, each with a sub-child
        var handoverFolderId = Guid.NewGuid();
        var child1Id = Guid.NewGuid();
        var child2Id = Guid.NewGuid();
        var grandChildId = Guid.NewGuid();

        db.Folders.AddRange(
            new Folder
            {
                Id = handoverFolderId, TenantId = tenantId, Name = "[Bàn giao]",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                IsPendingHandover = true, ParentFolderId = null
            },
            new Folder
            {
                Id = child1Id, TenantId = tenantId, Name = "Báo cáo Q1",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                ParentFolderId = handoverFolderId
            },
            new Folder
            {
                Id = child2Id, TenantId = tenantId, Name = "Kế hoạch",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                ParentFolderId = handoverFolderId
            },
            new Folder
            {
                Id = grandChildId, TenantId = tenantId, Name = "Sub",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                ParentFolderId = child1Id
            });

        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.MovedFolders.Should().Be(2);

        // Direct children moved to root
        var c1 = await db.Folders.FindAsync(child1Id);
        var c2 = await db.Folders.FindAsync(child2Id);
        c1!.ParentFolderId.Should().BeNull();
        c2!.ParentFolderId.Should().BeNull();

        // Grand-child untouched (still under child1)
        var gc = await db.Folders.FindAsync(grandChildId);
        gc!.ParentFolderId.Should().Be(child1Id);

        // Handover folder deleted
        var deleted = await db.Folders.FindAsync(handoverFolderId);
        deleted.Should().BeNull();

        // MoveAsync called once per direct child
        physicalMoveMock.Verify(
            s => s.MoveAsync(
                It.Is<StorageNode>(n => n.Id == child1Id || n.Id == child2Id),
                null,
                It.IsAny<DriveRef>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        // Audit log written
        var audit = db.AuditLogs.FirstOrDefault(a => a.Action == "CONFIRM_HANDOVER_RECEIPT");
        audit.Should().NotBeNull();
        audit!.EntityId.Should().Be(handoverFolderId);
    }

    // -----------------------------------------------------------------------
    // Name collision → NextFreeName
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Confirm_NameCollision_UsesNextFreeName()
    {
        var (handler, db, userId, tenantId, _, _) = BuildSut();

        var handoverFolderId = Guid.NewGuid();
        var conflictingFolderId = Guid.NewGuid();
        var childId = Guid.NewGuid();

        db.Folders.AddRange(
            new Folder
            {
                Id = handoverFolderId, TenantId = tenantId, Name = "[Bàn giao]",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                IsPendingHandover = true, ParentFolderId = null
            },
            // Existing root folder with same name as child
            new Folder
            {
                Id = conflictingFolderId, TenantId = tenantId, Name = "Báo cáo",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                ParentFolderId = null
            },
            // Child inside handover folder with conflicting name
            new Folder
            {
                Id = childId, TenantId = tenantId, Name = "Báo cáo",
                DriveKind = DriveKind.Personal, DriveOwnerId = userId,
                ParentFolderId = handoverFolderId
            });

        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeTrue();

        var movedChild = await db.Folders.FindAsync(childId);
        movedChild!.Name.Should().Be("Báo cáo (2)");
        movedChild.ParentFolderId.Should().BeNull();
    }

    // -----------------------------------------------------------------------
    // NotOwner
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Confirm_NotOwner_Fails()
    {
        var (handler, db, userId, tenantId, _, _) = BuildSut();

        var otherUser = Guid.NewGuid();
        var handoverFolderId = Guid.NewGuid();

        db.Folders.Add(new Folder
        {
            Id = handoverFolderId, TenantId = tenantId, Name = "[Bàn giao]",
            DriveKind = DriveKind.Personal, DriveOwnerId = otherUser,   // different owner
            IsPendingHandover = true
        });
        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(HandoverMessages.NotOwner);
    }

    // -----------------------------------------------------------------------
    // NotPending
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Confirm_NotPending_Fails()
    {
        var (handler, db, userId, tenantId, _, _) = BuildSut();

        var handoverFolderId = Guid.NewGuid();
        db.Folders.Add(new Folder
        {
            Id = handoverFolderId, TenantId = tenantId, Name = "Normal",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId,
            IsPendingHandover = false   // not pending
        });
        await db.SaveChangesAsync(default);

        var result = await handler.Handle(new ConfirmHandoverReceiptCommand(handoverFolderId), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain(HandoverMessages.NotPending);
    }
}
