using CleanArchCqrs.Infrastructure.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace CleanArchCqrs.Tests.Drive;

public class DropSingleProviderColumnsMigrationTests
{
    [Fact]
    public void UpRemovesTenantForeignKeyBeforeItsIndexAndColumn()
    {
        var operations = new DropSingleProviderColumns().UpOperations.ToList();
        var foreignKey = operations.FindIndex(o => o is DropForeignKeyOperation f
            && f.Table == "Tenants" && f.Name == "FK_Tenants_StorageProviders_StorageProviderId");
        var index = operations.FindIndex(o => o is DropIndexOperation i
            && i.Table == "Tenants" && i.Name == "IX_Tenants_StorageProviderId");
        var column = operations.FindIndex(o => o is DropColumnOperation c
            && c.Table == "Tenants" && c.Name == "StorageProviderId");
        Assert.True(foreignKey >= 0 && foreignKey < index && index < column);
    }

    [Fact]
    public void DownRestoresTheOriginalNullableRelationshipAfterColumnAndIndex()
    {
        var operations = new DropSingleProviderColumns().DownOperations.ToList();
        var column = operations.FindIndex(o => o is AddColumnOperation c
            && c.Table == "Tenants" && c.Name == "StorageProviderId" && c.IsNullable);
        var index = operations.FindIndex(o => o is CreateIndexOperation i
            && i.Table == "Tenants" && i.Name == "IX_Tenants_StorageProviderId");
        var foreignKey = operations.FindIndex(o => o is AddForeignKeyOperation f
            && f.Table == "Tenants" && f.Name == "FK_Tenants_StorageProviders_StorageProviderId"
            && f.PrincipalTable == "StorageProviders" && f.OnDelete == ReferentialAction.SetNull);
        Assert.True(column >= 0 && column < index && index < foreignKey);
    }
}
