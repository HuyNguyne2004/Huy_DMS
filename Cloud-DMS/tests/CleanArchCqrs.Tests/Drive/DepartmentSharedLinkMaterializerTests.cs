using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Drive;

public class DepartmentSharedLinkMaterializerTests
{
    private readonly Mock<IQuotaAllocationService> _quotaMock = new();

    private DepartmentSharedLinkMaterializer CreateMaterializer(Infrastructure.Persistence.AppDbContext context) =>
        new(context, _quotaMock.Object);

    [Fact]
    public async Task Materialize_MovesFileToTargetFolder_MovesQuota_RemovesLink()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();

        var tenantId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var ownerUserId = Guid.NewGuid();
        var targetFolderId = Guid.NewGuid();

        const long FileSizeBytes = 1024L * 1024 * 1024; // 1 GB

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            DepartmentId = deptId,
            OwningDepartmentId = deptId,
            OwnerId = ownerUserId,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = ownerUserId,
            Name = "linked-file.pdf",
            SizeBytes = FileSizeBytes,
            StorageKey = $"key-{Guid.NewGuid():N}"
        };
        context.FileEntries.Add(file);

        var link = new DepartmentSharedLink
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            DepartmentId = deptId,
            FileEntryId = file.Id,
            TargetFolderId = targetFolderId,
            SharedByUserId = ownerUserId
        };
        context.DepartmentSharedLinks.Add(link);
        await context.SaveChangesAsync(default);

        _quotaMock
            .Setup(q => q.MoveFileQuotaAsync(
                QuotaOwnerKind.User, ownerUserId,
                QuotaOwnerKind.DepartmentShared, deptId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileSizeBytes);

        var sut = CreateMaterializer(context);

        // Act
        var result = await sut.MaterializeAsync(ownerUserId, CancellationToken.None);

        // Assert
        result.FileIds.Should().ContainSingle().Which.Should().Be(file.Id);
        result.Bytes.Should().Be(FileSizeBytes);

        var fileDb = await context.FileEntries.FindAsync(file.Id);
        fileDb!.DriveKind.Should().Be(DriveKind.DepartmentShared);
        fileDb.DriveOwnerId.Should().Be(deptId);
        fileDb.OwningDepartmentId.Should().Be(deptId);
        fileDb.FolderId.Should().Be(targetFolderId);

        // Link should be removed (not committed yet, but tracked for removal)
        context.DepartmentSharedLinks.Local.Should().NotContain(l => l.Id == link.Id);

        _quotaMock.Verify(q => q.MoveFileQuotaAsync(
            QuotaOwnerKind.User, ownerUserId,
            QuotaOwnerKind.DepartmentShared, deptId,
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(file.Id)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Materialize_NoLinks_ReturnsEmpty()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var ownerUserId = Guid.NewGuid();

        var sut = CreateMaterializer(context);

        // Act
        var result = await sut.MaterializeAsync(ownerUserId, CancellationToken.None);

        // Assert
        result.FileIds.Should().BeEmpty();
        result.Bytes.Should().Be(0L);

        _quotaMock.Verify(q => q.MoveFileQuotaAsync(
            It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(),
            It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(),
            It.IsAny<IReadOnlyCollection<Guid>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }
}
