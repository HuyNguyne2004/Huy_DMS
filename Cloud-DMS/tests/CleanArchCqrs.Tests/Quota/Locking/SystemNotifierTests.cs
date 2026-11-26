using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota.Locking;

/// <summary>
/// Task-7: kiểm chứng SystemNotifier — tạo InApp row per recipient và email best-effort.
/// </summary>
public class SystemNotifierTests
{
    private readonly Mock<IEmailService> _emailMock = new();
    private readonly Mock<ILogger<SystemNotifier>> _loggerMock = new();

    private SystemNotifier CreateNotifier(Infrastructure.Persistence.AppDbContext ctx)
        => new(ctx, _emailMock.Object, _loggerMock.Object);

    private static User MakeUser(string name = "Người Dùng") => new()
    {
        Id = Guid.NewGuid(),
        FirstName = name,
        LastName = string.Empty,
        Email = $"{Guid.NewGuid():N}@test.com",
        IsActive = true
    };

    [Fact]
    public async Task Notify_CreatesInAppRowPerRecipient_WithType()
    {
        using var ctx = TestDbContextFactory.Create();
        var u1 = MakeUser("A");
        var u2 = MakeUser("B");
        ctx.Users.AddRange(u1, u2);
        await ctx.SaveChangesAsync();

        var notifier = CreateNotifier(ctx);
        await notifier.NotifyAsync(
            new[] { u1, u2 },
            "Tiêu đề test",
            "Nội dung test",
            NotificationType.QuotaLocked);

        var rows = await ctx.Notifications.ToListAsync();
        rows.Should().HaveCount(2);
        rows.Should().AllSatisfy(n =>
        {
            n.Channel.Should().Be(NotificationChannel.InApp);
            n.Type.Should().Be(NotificationType.QuotaLocked);
            n.Title.Should().Be("Tiêu đề test");
            n.IsRead.Should().BeFalse();
        });
        rows.Select(n => n.RecipientUserId).Should().BeEquivalentTo(new[] { u1.Id, u2.Id });
    }

    [Fact]
    public async Task Notify_EmailThrows_RowsStillSaved_NoException()
    {
        using var ctx = TestDbContextFactory.Create();
        var user = MakeUser("C");
        ctx.Users.Add(user);
        await ctx.SaveChangesAsync();

        _emailMock
            .Setup(e => e.SendSystemNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP fail"));

        var notifier = CreateNotifier(ctx);

        // Không được ném exception dù email lỗi
        await notifier.Invoking(n => n.NotifyAsync(
                new[] { user },
                "Tiêu đề",
                "Nội dung",
                NotificationType.QuotaLocked))
            .Should().NotThrowAsync();

        // Row vẫn phải được lưu
        var rows = await ctx.Notifications.ToListAsync();
        rows.Should().HaveCount(1);
        rows[0].RecipientUserId.Should().Be(user.Id);
    }
}
