using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace CleanArchCqrs.Tests.Drive;

/// <summary>
/// Kiểm tra cấu hình EF của schema drive (QuotaAllocation, ExternalFolder, Folder).
/// </summary>
public class DriveSchemaModelTests
{
    private static IEntityType Entity(Type type)
    {
        using var ctx = TestDbContextFactory.Create();
        return ctx.Model.FindEntityType(type)
            ?? throw new InvalidOperationException($"Không tìm thấy entity {type.Name} trong model.");
    }

    [Fact]
    public void ExternalFolder_HasUniqueIndex_OnProviderNodeKindNodeId()
        => Entity(typeof(ExternalFolder)).GetIndexes().Should().Contain(i =>
            i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "StorageProviderId", "NodeKind", "NodeId" }));

    [Fact]
    public void Folder_NoLongerHasUniqueIndex_OnTenantParentName()
        => Entity(typeof(Folder)).GetIndexes().Should().NotContain(i => i.IsUnique);

    [Fact]
    public void Folder_HasIndex_OnDriveKindDriveOwnerParent()
        => Entity(typeof(Folder)).GetIndexes().Should().Contain(i =>
            !i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "DriveKind", "DriveOwnerId", "ParentFolderId" }));

    [Fact]
    public void QuotaAllocation_VersionIsConcurrencyToken()
        => Entity(typeof(QuotaAllocation)).FindProperty("Version")!.IsConcurrencyToken.Should().BeTrue();

    [Fact]
    public void QuotaAllocation_HasUniqueIndex_OnOwnerKindOwnerIdProvider()
        => Entity(typeof(QuotaAllocation)).GetIndexes().Should().Contain(i =>
            i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "OwnerKind", "OwnerId", "StorageProviderId" }));

    [Fact]
    public void DepartmentSharedLink_FileEntryId_IsUnique()
    {
        var entity = Entity(typeof(DepartmentSharedLink));
        var indexes = entity.GetIndexes();
        var uniqueOnFileEntry = indexes.Any(i => i.IsUnique && i.Properties.Any(p => p.Name == "FileEntryId"));
        uniqueOnFileEntry.Should().BeTrue();
    }
}
