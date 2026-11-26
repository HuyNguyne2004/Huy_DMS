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

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// T-27 (Phase 6, US-04, E-05): kiểm chứng <see cref="QuotaNotificationService"/> — (a) luôn tạo
/// Notification kênh InApp, (b) gọi đúng method IEmailService tương ứng, (c) lỗi email (SMTP fail)
/// KHÔNG được ném ra ngoài (không làm hỏng luồng nghiệp vụ gọi service này).
/// </summary>
public class QuotaNotificationServiceTests
{
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<ILogger<QuotaNotificationService>> _loggerMock = new();

    private QuotaNotificationService CreateService(Infrastructure.Persistence.AppDbContext context)
        => new(context, _emailServiceMock.Object, _loggerMock.Object);

    private static User MakeUser(string firstName, string lastName, string email) => new()
    {
        Id = Guid.NewGuid(),
        FirstName = firstName,
        LastName = lastName,
        Email = email,
        IsActive = true
    };

    private static QuotaRequest MakeRequest(Guid requesterId, Guid approverId, long requestedBytes = 1024, long? approvedBytes = null) => new()
    {
        Id = Guid.NewGuid(),
        RequesterId = requesterId,
        ApproverId = approverId,
        QuotaType = "Storage",
        CurrentQuotaBytes = 0,
        RequestedAdditionalBytes = requestedBytes,
        ApprovedAdditionalBytes = approvedBytes,
        Reason = "Cần thêm dung lượng",
        Status = QuotaRequestStatus.Pending
    };

    [Fact]
    public async Task NotifyQuotaRequestCreatedAsync_CreatesInAppNotificationForApprover_AndSendsEmail()
    {
        using var context = TestDbContextFactory.Create();
        var requester = MakeUser("Req", "Ester", "requester@acme.com");
        var approver = MakeUser("App", "Rover", "approver@acme.com");
        var request = MakeRequest(requester.Id, approver.Id, requestedBytes: 2048);

        var service = CreateService(context);
        await service.NotifyQuotaRequestCreatedAsync(request, approver, requester, CancellationToken.None);

        var notification = await context.Notifications.FirstOrDefaultAsync(n => n.RecipientUserId == approver.Id);
        notification.Should().NotBeNull();
        notification!.Channel.Should().Be(NotificationChannel.InApp);
        notification.RelatedQuotaRequestId.Should().Be(request.Id);
        notification.Content.Should().Contain(requester.FullName);

        _emailServiceMock.Verify(e => e.SendQuotaRequestCreatedAsync(
            approver.Email, approver.FullName, requester.FullName, request.RequestedAdditionalBytes, request.Reason,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotifyQuotaRequestApprovedAsync_CreatesInAppNotificationForRequester_AndSendsEmail_WithApprovedAmount()
    {
        using var context = TestDbContextFactory.Create();
        var requester = MakeUser("Req", "Ester", "requester@acme.com");
        var approver = MakeUser("App", "Rover", "approver@acme.com");
        var request = MakeRequest(requester.Id, approver.Id, requestedBytes: 4096, approvedBytes: 4096);
        request.Status = QuotaRequestStatus.Approved;

        var service = CreateService(context);
        await service.NotifyQuotaRequestApprovedAsync(request, requester, CancellationToken.None);

        var notification = await context.Notifications.FirstOrDefaultAsync(n => n.RecipientUserId == requester.Id);
        notification.Should().NotBeNull();
        notification!.RelatedQuotaRequestId.Should().Be(request.Id);

        _emailServiceMock.Verify(e => e.SendQuotaRequestApprovedAsync(
            requester.Email, requester.FullName, 4096, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotifyQuotaRequestPartiallyApprovedAsync_SendsEmail_WithRequestedAndApprovedAmounts()
    {
        using var context = TestDbContextFactory.Create();
        var requester = MakeUser("Req", "Ester", "requester@acme.com");
        var approver = MakeUser("App", "Rover", "approver@acme.com");
        var request = MakeRequest(requester.Id, approver.Id, requestedBytes: 8192, approvedBytes: 2048);
        request.Status = QuotaRequestStatus.PartiallyApproved;

        var service = CreateService(context);
        await service.NotifyQuotaRequestPartiallyApprovedAsync(request, requester, CancellationToken.None);

        var notification = await context.Notifications.FirstOrDefaultAsync(n => n.RecipientUserId == requester.Id);
        notification.Should().NotBeNull();

        _emailServiceMock.Verify(e => e.SendQuotaRequestPartiallyApprovedAsync(
            requester.Email, requester.FullName, 8192, 2048, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotifyQuotaRequestRejectedAsync_CreatesNotificationAndSendsEmail_WithRejectionReason()
    {
        using var context = TestDbContextFactory.Create();
        var requester = MakeUser("Req", "Ester", "requester@acme.com");
        var approver = MakeUser("App", "Rover", "approver@acme.com");
        var request = MakeRequest(requester.Id, approver.Id);
        request.Status = QuotaRequestStatus.Rejected;
        request.RejectionReason = "Không đủ quota của đơn vị.";

        var service = CreateService(context);
        await service.NotifyQuotaRequestRejectedAsync(request, requester, CancellationToken.None);

        var notification = await context.Notifications.FirstOrDefaultAsync(n => n.RecipientUserId == requester.Id);
        notification.Should().NotBeNull();
        notification!.Content.Should().Contain("Không đủ quota của đơn vị.");

        _emailServiceMock.Verify(e => e.SendQuotaRequestRejectedAsync(
            requester.Email, requester.FullName, "Không đủ quota của đơn vị.", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotifyQuotaGrantExpiredAsync_CreatesNotificationAndSendsEmail()
    {
        using var context = TestDbContextFactory.Create();
        var requester = MakeUser("Req", "Ester", "requester@acme.com");
        var grant = new QuotaGrant
        {
            Id = Guid.NewGuid(),
            QuotaRequestId = Guid.NewGuid(),
            AccountId = requester.Id,
            GrantedBytes = 1024 * 1024,
            ExpiresAt = DateTime.UtcNow,
            Status = QuotaGrantStatus.Expired
        };

        var service = CreateService(context);
        await service.NotifyQuotaGrantExpiredAsync(grant, requester, CancellationToken.None);

        var notification = await context.Notifications.FirstOrDefaultAsync(n => n.RecipientUserId == requester.Id);
        notification.Should().NotBeNull();
        notification!.RelatedQuotaRequestId.Should().Be(grant.QuotaRequestId);

        _emailServiceMock.Verify(e => e.SendQuotaGrantExpiredAsync(
            requester.Email, requester.FullName, grant.GrantedBytes, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotifyQuotaRequestCreatedAsync_EmailThrows_DoesNotPropagate_NotificationStillCreated()
    {
        using var context = TestDbContextFactory.Create();
        var requester = MakeUser("Req", "Ester", "requester@acme.com");
        var approver = MakeUser("App", "Rover", "approver@acme.com");
        var request = MakeRequest(requester.Id, approver.Id);

        _emailServiceMock
            .Setup(e => e.SendQuotaRequestCreatedAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP down"));

        var service = CreateService(context);

        // Lỗi email không được ném ra ngoài (BR: lỗi SMTP không làm hỏng giao dịch chính).
        var act = async () => await service.NotifyQuotaRequestCreatedAsync(request, approver, requester, CancellationToken.None);
        await act.Should().NotThrowAsync();

        var notification = await context.Notifications.FirstOrDefaultAsync(n => n.RecipientUserId == approver.Id);
        notification.Should().NotBeNull("Notification in-app phải được tạo bất kể email có gửi được hay không.");
    }

    [Fact]
    public async Task NotifyQuotaGrantExpiredAsync_EmailThrows_DoesNotPropagate()
    {
        using var context = TestDbContextFactory.Create();
        var requester = MakeUser("Req", "Ester", "requester@acme.com");
        var grant = new QuotaGrant
        {
            Id = Guid.NewGuid(),
            QuotaRequestId = Guid.NewGuid(),
            AccountId = requester.Id,
            GrantedBytes = 1024,
            ExpiresAt = DateTime.UtcNow,
            Status = QuotaGrantStatus.Expired
        };

        _emailServiceMock
            .Setup(e => e.SendQuotaGrantExpiredAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP down"));

        var service = CreateService(context);
        var act = async () => await service.NotifyQuotaGrantExpiredAsync(grant, requester, CancellationToken.None);
        await act.Should().NotThrowAsync();
    }
}
