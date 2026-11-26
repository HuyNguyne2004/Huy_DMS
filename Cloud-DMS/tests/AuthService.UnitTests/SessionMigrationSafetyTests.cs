using CloudDms.Auth.Infrastructure.Migrations;
using Xunit;
namespace AuthService.UnitTests;
public sealed class SessionMigrationSafetyTests
{
    [Fact]
    public void GuardRollbackFailsBeforeProducingDestructiveOperations() => Assert.Throws<NotSupportedException>(() => new AddAuthSecurityGuard().DownOperations);
    [Fact]
    public void PublicationRollbackFailsBeforeProducingDestructiveOperations() => Assert.Throws<NotSupportedException>(() => new AddAuthSessionPublicationAck().DownOperations);
    [Fact]
    public void RevocationGenerationRollbackCannotResurrectOldFamilies() => Assert.Throws<NotSupportedException>(() => new AddIdentitySessionGeneration().DownOperations);
}
