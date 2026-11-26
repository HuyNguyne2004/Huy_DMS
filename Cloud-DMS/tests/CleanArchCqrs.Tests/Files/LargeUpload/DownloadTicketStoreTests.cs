using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Services.Downloads;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Unit tests for DownloadTicketStore.
/// </summary>
public sealed class DownloadTicketStoreTests
{
    private static DownloadTicketStore BuildStore() =>
        new(new MemoryCache(new MemoryCacheOptions()));

    private static DownloadTicket MakeTicket(DateTimeOffset? issuedAt = null) =>
        new(
            TenantId: Guid.NewGuid(),
            UserId: Guid.NewGuid(),
            FileId: Guid.NewGuid(),
            DocumentVersion: 1,
            SessionId: Guid.NewGuid(),
            IssuedAt: issuedAt ?? DateTimeOffset.UtcNow,
            FirstUsedAt: null);

    [Fact]
    public void Issue_ThenTryUse_Succeeds()
    {
        var store = BuildStore();
        var ticket = MakeTicket();
        var token = store.Issue(ticket);

        var ok = store.TryUse(token, out var got);

        Assert.True(ok);
        Assert.NotNull(got);
        Assert.Equal(ticket.FileId, got!.FileId);
        Assert.NotNull(got.FirstUsedAt); // marked used
    }

    [Fact]
    public void Ticket_FreshUnused_IsValid()
    {
        // A freshly issued ticket should be accepted on first use
        var store = BuildStore();
        var ticket = MakeTicket();
        var token = store.Issue(ticket);
        Assert.False(string.IsNullOrEmpty(token));
        Assert.True(store.TryUse(token, out _));
    }

    [Fact]
    public void Ticket_UnusedAfter5Min_Rejected()
    {
        // Simulate an expired cache entry (TTL elapsed) using a mock IMemoryCache
        // that returns false for TryGetValue — equivalent to the entry having been evicted.
        var cacheMock = new Mock<IMemoryCache>();
        // TryGetValue always returns false (cache miss = ticket evicted)
        cacheMock.Setup(c => c.TryGetValue(It.IsAny<object>(), out It.Ref<object?>.IsAny))
            .Returns(false);
        // CreateEntry must return a non-null ICacheEntry so Issue() doesn't throw
        var entryMock = new Mock<ICacheEntry>();
        entryMock.SetupAllProperties();
        entryMock.Setup(e => e.ExpirationTokens).Returns(new List<Microsoft.Extensions.Primitives.IChangeToken>());
        entryMock.Setup(e => e.PostEvictionCallbacks).Returns(new List<PostEvictionCallbackRegistration>());
        cacheMock.Setup(c => c.CreateEntry(It.IsAny<object>())).Returns(entryMock.Object);

        var store = new DownloadTicketStore(cacheMock.Object);
        var ticket = MakeTicket();
        var token = store.Issue(ticket);

        // TryGetValue returns false → ticket is "expired"
        var ok = store.TryUse(token, out var result);

        Assert.False(ok);
        Assert.Null(result);
    }

    [Fact]
    public void Ticket_ReusableForRangeWithin24h()
    {
        var store = BuildStore();
        var ticket = MakeTicket();
        var token = store.Issue(ticket);

        // First use
        Assert.True(store.TryUse(token, out var first));
        Assert.NotNull(first!.FirstUsedAt);

        // Second use (Range request within 24h) also succeeds
        Assert.True(store.TryUse(token, out var second));
        Assert.Equal(first.FirstUsedAt, second!.FirstUsedAt);
    }

    [Fact]
    public void Ticket_WrongToken_Rejected()
    {
        var store = BuildStore();
        var ticket = MakeTicket();
        store.Issue(ticket);

        // Wrong token
        var ok = store.TryUse("not-a-real-token", out var got);
        Assert.False(ok);
        Assert.Null(got);
    }

    [Fact]
    public void Issue_ReturnsDifferentTokensEachTime()
    {
        var store = BuildStore();
        var t1 = store.Issue(MakeTicket());
        var t2 = store.Issue(MakeTicket());
        Assert.NotEqual(t1, t2);
    }

    [Fact]
    public void TryUse_EmptyToken_Rejected()
    {
        var store = BuildStore();
        Assert.False(store.TryUse("", out _));
        Assert.False(store.TryUse("   ", out _));
    }
}
