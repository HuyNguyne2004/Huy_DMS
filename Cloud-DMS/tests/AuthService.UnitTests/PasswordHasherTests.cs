using CloudDms.Auth.Infrastructure.Services;
using Xunit;
namespace AuthService.UnitTests;
public sealed class PasswordHasherTests
{
    [Fact] public void HashUsesConfiguredCostAndVerifiesOnlyMatchingPassword() { var hasher = new BCryptPasswordHasher(10); var password = Guid.NewGuid().ToString(); var hash = hasher.Hash(password); Assert.Contains("$10$", hash); Assert.True(hasher.Verify(password, hash)); Assert.False(hasher.Verify(password + "!", hash)); }
    [Theory][InlineData(0)][InlineData(9)][InlineData(17)] public void UnsafeOrMissingCostIsRejected(int cost) => Assert.Throws<ArgumentOutOfRangeException>(() => new BCryptPasswordHasher(cost));
}
