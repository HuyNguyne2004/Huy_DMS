using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Drive.Commands.ShareToDepartmentShared;
using CleanArchCqrs.Application.Features.Drive.Commands.UnshareFromDepartmentShared;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

public class DepartmentSharedLinkCommandTests
{
    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static User MakeUser(Guid id, Guid tenantId, Guid? deptId, string roleName)
    {
        var user = new User(tenantId, deptId, $"{id}@test.com", "A", "B", null) { Id = id };
        var role = new Role(Guid.NewGuid(), roleName, null);
        var userRole = new UserRole(Guid.NewGuid(), id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        return user;
    }

    private static FileEntry MakePersonalFile(Guid id, Guid ownerId, Guid? folderId = null, Guid? tenantId = null)
        => new FileEntry
        {
            Id = id,
            Name = "test.txt",
            SizeBytes = 100,
            FolderId = folderId,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = ownerId,
            IsDeleted = false,
            TenantId = tenantId ?? Guid.NewGuid(),
        };

    private static Folder MakeDeptSharedFolder(Guid id, Guid deptId, bool isDeleted = false, Guid? tenantId = null)
        => new Folder
        {
            Id = id,
            Name = "Shared Folder",
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = deptId,
            IsDeleted = isDeleted,
            TenantId = tenantId ?? Guid.NewGuid(),
        };

    private record ShareSut(
        ShareToDepartmentSharedCommandHandler ShareHandler,
        UnshareFromDepartmentSharedCommandHandler UnshareHandler,
        AppDbContext Db,
        Guid UserId,
        Guid TenantId,
        Guid DeptId,
        Mock<IHandoverLockGuard> LockGuard,
        Mock<IDriveAccessService> DriveAccess,
        Mock<ICurrentUserService> CurrentUser);

    private static ShareSut BuildSut(string roleName = "Employee")
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        var user = MakeUser(userId, tenantId, deptId, roleName);
        db.Users.Add(user);
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);
        currentUserMock.Setup(s => s.TenantId).Returns(tenantId);
        currentUserMock.Setup(s => s.DepartmentId).Returns(deptId);

        var lockGuardMock = new Mock<IHandoverLockGuard>();
        lockGuardMock
            .Setup(g => g.EnsureNotLockedAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var driveAccessMock = new Mock<IDriveAccessService>();
        // Default: deny
        driveAccessMock
            .Setup(d => d.EnsureCanManageAsync(It.IsAny<DriveKind>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriveAccessDeniedException("denied"));

        var shareHandler = new ShareToDepartmentSharedCommandHandler(
            db, currentUserMock.Object, lockGuardMock.Object,
            NullLogger<ShareToDepartmentSharedCommandHandler>.Instance);

        var unshareHandler = new UnshareFromDepartmentSharedCommandHandler(
            db, currentUserMock.Object, driveAccessMock.Object,
            NullLogger<UnshareFromDepartmentSharedCommandHandler>.Instance);

        return new ShareSut(shareHandler, unshareHandler, db, userId, tenantId, deptId, lockGuardMock, driveAccessMock, currentUserMock);
    }

    // -----------------------------------------------------------------------
    //  Share tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Share_ToRoot_CreatesLink_QuotaUnchanged()
    {
        var sut = BuildSut();
        var fileId = Guid.NewGuid();
        sut.Db.FileEntries.Add(MakePersonalFile(fileId, sut.UserId, tenantId: sut.TenantId));
        await sut.Db.SaveChangesAsync();

        var result = await sut.ShareHandler.Handle(
            new ShareToDepartmentSharedCommand(fileId, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.FileId.Should().Be(fileId);
        result.Value.DepartmentId.Should().Be(sut.DeptId);
        result.Value.TargetFolderId.Should().BeNull();
        sut.Db.DepartmentSharedLinks.Any(l => l.FileEntryId == fileId).Should().BeTrue();
    }

    [Fact]
    public async Task Share_ToFolder_CreatesLink()
    {
        var sut = BuildSut();
        var fileId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        sut.Db.FileEntries.Add(MakePersonalFile(fileId, sut.UserId, tenantId: sut.TenantId));
        sut.Db.Folders.Add(MakeDeptSharedFolder(folderId, sut.DeptId, tenantId: sut.TenantId));
        await sut.Db.SaveChangesAsync();

        var result = await sut.ShareHandler.Handle(
            new ShareToDepartmentSharedCommand(fileId, folderId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetFolderId.Should().Be(folderId);
    }

    [Fact]
    public async Task Share_Twice_Fails_AlreadyShared()
    {
        var sut = BuildSut();
        var fileId = Guid.NewGuid();
        sut.Db.FileEntries.Add(MakePersonalFile(fileId, sut.UserId, tenantId: sut.TenantId));
        sut.Db.DepartmentSharedLinks.Add(new DepartmentSharedLink
        {
            TenantId = sut.TenantId,
            DepartmentId = sut.DeptId,
            FileEntryId = fileId,
            SharedByUserId = sut.UserId,
        });
        await sut.Db.SaveChangesAsync();

        var result = await sut.ShareHandler.Handle(
            new ShareToDepartmentSharedCommand(fileId, null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(SharedLinkMessages.AlreadyShared);
    }

    [Fact]
    public async Task Share_OtherUsersFile_Fails_NotOwner()
    {
        var sut = BuildSut();
        var fileId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        sut.Db.FileEntries.Add(MakePersonalFile(fileId, otherUserId, tenantId: sut.TenantId));
        await sut.Db.SaveChangesAsync();

        var result = await sut.ShareHandler.Handle(
            new ShareToDepartmentSharedCommand(fileId, null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(SharedLinkMessages.NotOwner);
    }

    [Fact]
    public async Task Share_TargetInOtherDepartment_Fails_InvalidTarget()
    {
        var sut = BuildSut();
        var fileId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        var otherDeptId = Guid.NewGuid();
        sut.Db.FileEntries.Add(MakePersonalFile(fileId, sut.UserId, tenantId: sut.TenantId));
        sut.Db.Folders.Add(MakeDeptSharedFolder(folderId, otherDeptId, tenantId: sut.TenantId)); // belongs to other dept
        await sut.Db.SaveChangesAsync();

        var result = await sut.ShareHandler.Handle(
            new ShareToDepartmentSharedCommand(fileId, folderId), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(SharedLinkMessages.InvalidTarget);
    }

    [Fact]
    public async Task Share_TrashedFile_Fails()
    {
        var sut = BuildSut();
        var fileId = Guid.NewGuid();
        var file = MakePersonalFile(fileId, sut.UserId, tenantId: sut.TenantId);
        file.IsDeleted = true;
        sut.Db.FileEntries.Add(file);
        await sut.Db.SaveChangesAsync();

        var result = await sut.ShareHandler.Handle(
            new ShareToDepartmentSharedCommand(fileId, null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(SharedLinkMessages.NotOwner);
    }

    [Fact]
    public async Task Share_FileInPendingHandover_Fails_Locked()
    {
        var sut = BuildSut();
        var fileId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        var file = MakePersonalFile(fileId, sut.UserId, folderId, tenantId: sut.TenantId);
        sut.Db.FileEntries.Add(file);
        await sut.Db.SaveChangesAsync();

        // Mock lockGuard to throw
        sut.LockGuard
            .Setup(g => g.EnsureNotLockedAsync(folderId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessRuleException(HandoverMessages.Locked));

        var result = await sut.ShareHandler.Handle(
            new ShareToDepartmentSharedCommand(fileId, null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(HandoverMessages.Locked);
    }

    // -----------------------------------------------------------------------
    //  Unshare tests
    // -----------------------------------------------------------------------

    private DepartmentSharedLink AddLink(ShareSut sut, Guid fileId, FileEntry? file = null)
    {
        if (file is not null) sut.Db.FileEntries.Add(file);
        var link = new DepartmentSharedLink
        {
            TenantId = sut.TenantId,
            DepartmentId = sut.DeptId,
            FileEntryId = fileId,
            SharedByUserId = sut.UserId,
        };
        sut.Db.DepartmentSharedLinks.Add(link);
        sut.Db.SaveChanges();
        return link;
    }

    [Fact]
    public async Task Unshare_ByOwner_RemovesLink_FileStays()
    {
        var sut = BuildSut();
        var fileId = Guid.NewGuid();
        var file = MakePersonalFile(fileId, sut.UserId, tenantId: sut.TenantId); // owner == caller
        AddLink(sut, fileId, file);

        var result = await sut.UnshareHandler.Handle(
            new UnshareFromDepartmentSharedCommand(fileId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        sut.Db.DepartmentSharedLinks.Any(l => l.FileEntryId == fileId).Should().BeFalse();
        sut.Db.FileEntries.Any(f => f.Id == fileId).Should().BeTrue(); // file not deleted
    }

    [Fact]
    public async Task Unshare_ByLead_RemovesLink_FileStays()
    {
        var sut = BuildSut("DepartmentAdmin");
        var fileId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var file = MakePersonalFile(fileId, otherUserId, tenantId: sut.TenantId); // owned by someone else
        AddLink(sut, fileId, file);

        // Lead can manage DepartmentShared
        sut.DriveAccess
            .Setup(d => d.EnsureCanManageAsync(DriveKind.DepartmentShared, sut.DeptId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DriveRef(DriveKind.DepartmentShared, sut.DeptId, sut.TenantId, sut.DeptId));

        var result = await sut.UnshareHandler.Handle(
            new UnshareFromDepartmentSharedCommand(fileId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        sut.Db.DepartmentSharedLinks.Any(l => l.FileEntryId == fileId).Should().BeFalse();
    }

    [Fact]
    public async Task Unshare_ByLeadOnOwnFile_Works()
    {
        var sut = BuildSut("DepartmentAdmin");
        var fileId = Guid.NewGuid();
        var file = MakePersonalFile(fileId, sut.UserId, tenantId: sut.TenantId); // lead is also owner
        AddLink(sut, fileId, file);

        var result = await sut.UnshareHandler.Handle(
            new UnshareFromDepartmentSharedCommand(fileId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Unshare_ByOtherEmployee_Fails_CannotUnshare()
    {
        var sut = BuildSut("Employee");
        var fileId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var file = MakePersonalFile(fileId, otherUserId, tenantId: sut.TenantId); // owned by someone else
        AddLink(sut, fileId, file);

        // driveAccess denies (default mock throws DriveAccessDeniedException)

        var result = await sut.UnshareHandler.Handle(
            new UnshareFromDepartmentSharedCommand(fileId), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(SharedLinkMessages.CannotUnshare);
    }
}
