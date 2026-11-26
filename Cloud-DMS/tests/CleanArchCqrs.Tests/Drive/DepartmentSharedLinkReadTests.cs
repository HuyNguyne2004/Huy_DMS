using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentFiles;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

/// <summary>
/// Tests for Task 3: listing linked files in Kho chung (DepartmentShared) and flagging personal files.
/// </summary>
public class DepartmentSharedLinkReadTests
{
    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static (AppDbContext db, Guid tenantId, Guid deptId, Guid ownerId,
        FileEntry file, User owner) SeedBaseScenario(bool fileDeleted = false)
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();

        var empRole = new Role(Guid.NewGuid(), "Employee", null);
        db.Roles.Add(empRole);

        var owner = new User(tenantId, deptId, $"{ownerId:N}@test.com", "Nguyen", "Van A", null) { Id = ownerId };
        db.Users.Add(owner);

        var file = new FileEntry
        {
            TenantId = tenantId,
            OwnerId = ownerId,
            DriveOwnerId = ownerId,
            DriveKind = DriveKind.Personal,
            Name = "report.pdf",
            SizeBytes = 1024,
            IsDeleted = fileDeleted,
            Lifecycle = FileLifecycle.Active,
            ContentType = "application/pdf"
        };
        db.FileEntries.Add(file);
        db.SaveChanges();

        return (db, tenantId, deptId, ownerId, file, owner);
    }

    private static DriveChildrenReader MakeReader(AppDbContext db) => new DriveChildrenReader(db);

    // -----------------------------------------------------------------------
    //  Kho chung listing includes linked file with author
    // -----------------------------------------------------------------------

    [Fact]
    public async Task SharedListing_IncludesLinkedFile_WithAuthor()
    {
        var (db, tenantId, deptId, ownerId, file, owner) = SeedBaseScenario();

        // Add DepartmentSharedLink to root of Kho chung (TargetFolderId = null)
        var link = new DepartmentSharedLink
        {
            TenantId = tenantId,
            DepartmentId = deptId,
            FileEntryId = file.Id,
            TargetFolderId = null,
            SharedByUserId = ownerId
        };
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        var reader = MakeReader(db);
        var driveRef = new DriveRef(DriveKind.DepartmentShared, deptId, tenantId, deptId);
        var result = await reader.ReadAsync(driveRef, null, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var linked = result.Value.Files.Should().ContainSingle(f => f.Id == file.Id).Subject;
        linked.IsSharedLink.Should().BeTrue();
        linked.AuthorName.Should().Be("Nguyen Van A");
    }

    // -----------------------------------------------------------------------
    //  Linked file in moved/renamed folder still shown
    // -----------------------------------------------------------------------

    [Fact]
    public async Task SharedListing_LinkedFileInRenamedOrMovedFolder_StillShown()
    {
        var (db, tenantId, deptId, ownerId, file, owner) = SeedBaseScenario();

        // Folder was renamed — the link is still valid; we just check it still shows
        var targetFolder = new Folder
        {
            TenantId = tenantId,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = deptId,
            Name = "Renamed Folder",
            IsDeleted = false
        };
        db.Folders.Add(targetFolder);

        var link = new DepartmentSharedLink
        {
            TenantId = tenantId,
            DepartmentId = deptId,
            FileEntryId = file.Id,
            TargetFolderId = targetFolder.Id,
            SharedByUserId = ownerId
        };
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        var reader = MakeReader(db);
        var driveRef = new DriveRef(DriveKind.DepartmentShared, deptId, tenantId, deptId);
        var result = await reader.ReadAsync(driveRef, targetFolder.Id, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Files.Should().Contain(f => f.Id == file.Id && f.IsSharedLink);
    }

    // -----------------------------------------------------------------------
    //  Link to deleted folder hides file
    // -----------------------------------------------------------------------

    [Fact]
    public async Task SharedListing_LinkToDeletedFolder_Hidden()
    {
        var (db, tenantId, deptId, ownerId, file, owner) = SeedBaseScenario();

        // The link targets a non-null TargetFolderId that is soft-deleted
        var deletedFolder = new Folder
        {
            TenantId = tenantId,
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = deptId,
            Name = "Old Folder",
            IsDeleted = true
        };
        db.Folders.Add(deletedFolder);

        var link = new DepartmentSharedLink
        {
            TenantId = tenantId,
            DepartmentId = deptId,
            FileEntryId = file.Id,
            TargetFolderId = deletedFolder.Id,  // points at a soft-deleted folder
            SharedByUserId = ownerId
        };
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        var reader = MakeReader(db);
        var driveRef = new DriveRef(DriveKind.DepartmentShared, deptId, tenantId, deptId);
        // Root listing: link targets a (deleted) subfolder so shouldn't appear at root
        var rootResult = await reader.ReadAsync(driveRef, null, CancellationToken.None);
        rootResult.IsSuccess.Should().BeTrue();
        rootResult.Value.Files.Should().NotContain(f => f.Id == file.Id);

        // Also verify: even if we try to navigate into deletedFolder, we get a "not found" failure
        var folderResult = await reader.ReadAsync(driveRef, deletedFolder.Id, CancellationToken.None);
        folderResult.IsSuccess.Should().BeFalse("deleted folder should not be navigable");
    }

    // -----------------------------------------------------------------------
    //  Personal listing flags IsSharedToDepartment
    // -----------------------------------------------------------------------

    [Fact]
    public async Task PersonalListing_FlagsSharedToDepartment()
    {
        var (db, tenantId, deptId, ownerId, file, owner) = SeedBaseScenario();

        var link = new DepartmentSharedLink
        {
            TenantId = tenantId,
            DepartmentId = deptId,
            FileEntryId = file.Id,
            TargetFolderId = null,
            SharedByUserId = ownerId
        };
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        var reader = MakeReader(db);
        var driveRef = new DriveRef(DriveKind.Personal, ownerId, tenantId, null);
        var result = await reader.ReadAsync(driveRef, null, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value.Files.Should().ContainSingle(f => f.Id == file.Id).Subject;
        dto.IsSharedToDepartment.Should().BeTrue();
        dto.IsSharedLink.Should().BeFalse();
    }

    // -----------------------------------------------------------------------
    //  GetDepartmentFiles handler includes linked personal file
    // -----------------------------------------------------------------------

    [Fact]
    public async Task GetDeptFiles_IncludesLinkedPersonalFile_WithIsSharedLink()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();

        // Setup tenant and department
        var tenant = new Tenant(tenantId, "Test Tenant", "TT", 100L * 1024 * 1024 * 1024);
        db.Tenants.Add(tenant);

        var dept = new Department
        {
            Id = deptId,
            TenantId = tenantId,
            Name = "Dept B",
            Code = "B",
            StorageQuotaBytes = 10L * 1024 * 1024 * 1024,
            IsActive = true
        };
        db.Departments.Add(dept);

        // Employee in a different department (Dept A) who owns the file
        var empRole = new Role(Guid.NewGuid(), "Employee", null);
        db.Roles.Add(empRole);
        var otherDeptId = Guid.NewGuid();
        var owner = new User(tenantId, otherDeptId, "emp@a.com", "Nguyen", "Van A", null) { Id = otherUserId };
        db.Users.Add(owner);

        // Personal file owned by the employee
        var personalFile = new FileEntry
        {
            TenantId = tenantId,
            OwnerId = otherUserId,
            DriveOwnerId = otherUserId,
            DriveKind = DriveKind.Personal,
            Name = "shared-to-b.pdf",
            SizeBytes = 512,
            IsDeleted = false,
            Lifecycle = FileLifecycle.Active,
            ContentType = "application/pdf"
        };
        db.FileEntries.Add(personalFile);

        // Link the file to Dept B's Kho chung
        var link = new DepartmentSharedLink
        {
            TenantId = tenantId,
            DepartmentId = deptId,
            FileEntryId = personalFile.Id,
            TargetFolderId = null,
            SharedByUserId = otherUserId
        };
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        // Build handler with no current user (falls back to driveAccessService)
        var driveRef = new DriveRef(DriveKind.DepartmentShared, deptId, tenantId, deptId);
        var driveAccessMock = new Mock<IDriveAccessService>();
        driveAccessMock
            .Setup(s => s.EnsureCanManageAsync(DriveKind.DepartmentShared, deptId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(driveRef);

        var handler = new GetDepartmentFilesQueryHandler(db, driveAccessMock.Object);
        var query = new GetDepartmentFilesQuery { DepartmentId = deptId, PageNumber = 1, PageSize = 50 };

        var result = await handler.Handle(query, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var linked = result.Value!.Files.Should().Contain(f => f.Id == personalFile.Id).Subject;
        linked.IsSharedLink.Should().BeTrue();
        linked.OwnerName.Should().Contain("Nguyen");
    }
}
