using CloudDms.Auth.API.Security;
using Xunit;

namespace AuthService.UnitTests;

public sealed class BrowserOriginPolicyTests
{
    [Fact]
    public void EmptyAllowedListIsRejected()
        => Assert.Throws<ArgumentException>(() => new BrowserOriginPolicy([]));

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("ftp://example.test")]
    [InlineData("https://example.test/path")]
    [InlineData("https://example.test?q=1")]
    [InlineData("https://user@example.test")]
    public void InvalidOriginInAllowlistIsRejected(string origin)
        => Assert.Throws<ArgumentException>(() => new BrowserOriginPolicy([origin]));

    [Fact]
    public void AllowsReturnsFalseForNull()
    {
        var policy = new BrowserOriginPolicy(["https://app.example.test"]);
        Assert.False(policy.Allows(null));
    }

    [Fact]
    public void AllowsReturnsFalseForDisallowedOrigin()
    {
        var policy = new BrowserOriginPolicy(["https://app.example.test"]);
        Assert.False(policy.Allows("https://evil.example.test"));
        Assert.False(policy.Allows("https://app.example.test.evil.test"));
    }

    [Fact]
    public void AllowsReturnsTrueForExactHttpsOrigin()
    {
        var policy = new BrowserOriginPolicy(["https://app.example.test"]);
        Assert.True(policy.Allows("https://app.example.test"));
    }

    [Fact]
    public void AllowsIsCaseInsensitive()
    {
        var policy = new BrowserOriginPolicy(["https://App.Example.Test"]);
        Assert.True(policy.Allows("https://app.example.test"));
        Assert.True(policy.Allows("HTTPS://APP.EXAMPLE.TEST"));
    }

    [Theory]
    [InlineData("https://app.example.test/path")]
    [InlineData("https://app.example.test?q=1")]
    public void AllowsReturnsFalseForOriginWithPathOrQuery(string origin)
    {
        var policy = new BrowserOriginPolicy(["https://app.example.test"]);
        Assert.False(policy.Allows(origin));
    }

    [Fact]
    public void MultipleOriginsAllAllowed()
    {
        var policy = new BrowserOriginPolicy(["https://app.example.test", "http://localhost:3000"]);
        Assert.True(policy.Allows("https://app.example.test"));
        Assert.True(policy.Allows("http://localhost:3000"));
        Assert.False(policy.Allows("http://localhost:4000"));
    }
}
