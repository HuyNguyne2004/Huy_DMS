using CleanArchCqrs.Infrastructure.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace CleanArchCqrs.Tests.Drive;

public class NotificationMigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecipientForeignKeyAlwaysHasASupportingIndex(bool downgrade)
    {
        var migration = new AddNotificationType();
        var operations = (downgrade ? migration.DownOperations : migration.UpOperations).ToList();
        var create = operations.FindIndex(o => o is CreateIndexOperation i
            && i.Table == "Notifications" && i.Columns[0] == "RecipientUserId");
        var drop = operations.FindIndex(o => o is DropIndexOperation i && i.Table == "Notifications");
        Assert.True(create >= 0 && create < drop,
            "Create the replacement index before dropping the index supporting the recipient foreign key.");
        Assert.DoesNotContain(operations, o => o is DropForeignKeyOperation);
    }
}
