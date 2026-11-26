using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using CleanArchCqrs.Application.Features.Notifications.Commands.MarkAllNotificationsRead;
using CleanArchCqrs.Application.Features.Notifications.Commands.MarkNotificationRead;
using CleanArchCqrs.Application.Features.Notifications.Queries.GetMyNotifications;
using CleanArchCqrs.Application.Features.Notifications.Queries.GetMyUnreadNotificationCount;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Notifications;

/// <summary>
/// Kiểm chứng 4 handler thông báo: GetMyNotifications, GetMyUnreadNotificationCount,
/// MarkNotificationRead, MarkAllNotificationsRead.
/// </summary>
public class NotificationHandlersTests
{
    private static readonly Guid UserId1 = Guid.NewGuid();
    private static readonly Guid UserId2 = Guid.NewGuid();

    private static Mock<ICurrentUserService> MakeCurrentUser(Guid userId)
    {
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(s => s.UserId).Returns(userId);
        return mock;
    }

    private static Mock<IDateTimeProvider> MakeDateTimeProvider(DateTime now)
    {
        var mock = new Mock<IDateTimeProvider>();
        mock.Setup(s => s.UtcNow).Returns(now);
        return mock;
    }

    private static Notification MakeNotification(Guid recipientId, bool isRead = false, DateTime? createdAt = null) => new()
    {
        Id = Guid.NewGuid(),
        RecipientUserId = recipientId,
        Channel = NotificationChannel.InApp,
        Type = NotificationType.QuotaRequest,
        Title = "Tiêu đề",
        Content = "Nội dung",
        IsRead = isRead,
        CreatedAt = createdAt ?? DateTime.UtcNow
    };

    [Fact]
    public async Task GetMy_ReturnsOnlyCallersNotifications_NewestFirst_Paged()
    {
        // Dùng IDateTimeProvider giả trả về 2 mốc thời gian khác nhau để tránh bị ghi đè bởi AppDbContext.
        var t1 = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var times = new Queue<DateTime>(new[] { t1, t2, t2 }); // 3 lần save: older, newer, otherUser

        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<CleanArchCqrs.Infrastructure.Persistence.AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var dtpMock = new Mock<IDateTimeProvider>();
        dtpMock.Setup(d => d.UtcNow).Returns(() => times.TryDequeue(out var t) ? t : DateTime.UtcNow);

        using var ctx = new CleanArchCqrs.Infrastructure.Persistence.AppDbContext(options, dtpMock.Object);
        ctx.Database.EnsureCreated();

        var older = MakeNotification(UserId1);
        var newer = MakeNotification(UserId1);
        var otherUser = MakeNotification(UserId2);

        ctx.Notifications.Add(older); await ctx.SaveChangesAsync();
        ctx.Notifications.Add(newer); await ctx.SaveChangesAsync();
        ctx.Notifications.Add(otherUser); await ctx.SaveChangesAsync();

        var handler = new GetMyNotificationsQueryHandler(ctx, MakeCurrentUser(UserId1).Object);
        var result = await handler.Handle(new GetMyNotificationsQuery(1, 20), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TotalCount.Should().Be(2);
        result.Value.Items.First().Id.Should().Be(newer.Id);
        result.Value.Items.Last().Id.Should().Be(older.Id);
    }

    [Fact]
    public async Task GetMy_PageSizeClampedTo50()
    {
        using var ctx = TestDbContextFactory.Create();

        var handler = new GetMyNotificationsQueryHandler(ctx, MakeCurrentUser(UserId1).Object);
        var result = await handler.Handle(new GetMyNotificationsQuery(1, 999), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.PageSize.Should().Be(50);
    }

    [Fact]
    public async Task UnreadCount_CountsOnlyCallersUnread()
    {
        using var ctx = TestDbContextFactory.Create();

        ctx.Notifications.AddRange(
            MakeNotification(UserId1, isRead: false),
            MakeNotification(UserId1, isRead: true),
            MakeNotification(UserId2, isRead: false));
        await ctx.SaveChangesAsync();

        var handler = new GetMyUnreadNotificationCountQueryHandler(ctx, MakeCurrentUser(UserId1).Object);
        var result = await handler.Handle(new GetMyUnreadNotificationCountQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(1);
    }

    [Fact]
    public async Task MarkRead_OtherUsersNotification_FailsAndUnchanged()
    {
        using var ctx = TestDbContextFactory.Create();

        var notif = MakeNotification(UserId2, isRead: false);
        ctx.Notifications.Add(notif);
        await ctx.SaveChangesAsync();

        var handler = new MarkNotificationReadCommandHandler(
            ctx,
            MakeCurrentUser(UserId1).Object,
            MakeDateTimeProvider(DateTime.UtcNow).Object);

        var result = await handler.Handle(new MarkNotificationReadCommand(notif.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Không tìm thấy thông báo.");
        (await ctx.Notifications.FindAsync(notif.Id))!.IsRead.Should().BeFalse();
    }

    [Fact]
    public async Task MarkRead_SetsIsReadAndReadAt()
    {
        using var ctx = TestDbContextFactory.Create();

        var notif = MakeNotification(UserId1, isRead: false);
        ctx.Notifications.Add(notif);
        await ctx.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var handler = new MarkNotificationReadCommandHandler(
            ctx,
            MakeCurrentUser(UserId1).Object,
            MakeDateTimeProvider(now).Object);

        var result = await handler.Handle(new MarkNotificationReadCommand(notif.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeTrue();

        var updated = await ctx.Notifications.FindAsync(notif.Id);
        updated!.IsRead.Should().BeTrue();
        updated.ReadAt.Should().Be(now);
    }

    [Fact]
    public async Task MarkAllRead_ReturnsCount_AndDoesNotDelete()
    {
        using var ctx = TestDbContextFactory.Create();

        var unread1 = MakeNotification(UserId1, isRead: false);
        var unread2 = MakeNotification(UserId1, isRead: false);
        var alreadyRead = MakeNotification(UserId1, isRead: true);
        var otherUser = MakeNotification(UserId2, isRead: false);

        ctx.Notifications.AddRange(unread1, unread2, alreadyRead, otherUser);
        await ctx.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var handler = new MarkAllNotificationsReadCommandHandler(
            ctx,
            MakeCurrentUser(UserId1).Object,
            MakeDateTimeProvider(now).Object);

        var result = await handler.Handle(new MarkAllNotificationsReadCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(2);

        ctx.Notifications.Count().Should().Be(4);
        ctx.Notifications.Count(n => n.RecipientUserId == UserId1 && n.IsRead).Should().Be(3);
        ctx.Notifications.Where(n => n.RecipientUserId == UserId2).Single().IsRead.Should().BeFalse();
    }
}
