using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Quota;

public class QuotaRequestModelsTests
{
    [Fact]
    public void QuotaRequest_DefaultStatus_ShouldBePending()
    {
        var request = new QuotaRequest();

        request.Status.Should().Be(QuotaRequestStatus.Pending);
        request.QuotaType.Should().Be("Storage");
        request.IsTemporary.Should().BeFalse();
        request.ApprovedAdditionalBytes.Should().BeNull();
        request.RejectionReason.Should().BeNull();
    }

    [Fact]
    public void QuotaRequestStatus_ShouldHaveExactlyFiveValues()
    {
        var values = Enum.GetValues<QuotaRequestStatus>();

        values.Should().BeEquivalentTo(new[]
        {
            QuotaRequestStatus.Pending,
            QuotaRequestStatus.Approved,
            QuotaRequestStatus.PartiallyApproved,
            QuotaRequestStatus.Rejected,
            QuotaRequestStatus.Cancelled
        });
    }

    [Fact]
    public void QuotaGrant_DefaultStatus_ShouldBeActive()
    {
        var grant = new QuotaGrant();

        grant.Status.Should().Be(QuotaGrantStatus.Active);
    }

    [Fact]
    public void QuotaGrantStatus_ShouldHaveExactlyTwoValues()
    {
        var values = Enum.GetValues<QuotaGrantStatus>();

        values.Should().BeEquivalentTo(new[]
        {
            QuotaGrantStatus.Active,
            QuotaGrantStatus.Expired
        });
    }

    [Fact]
    public void QuotaHistory_DefaultValues_ShouldBeSetCorrectly()
    {
        var history = new QuotaHistory();

        history.QuotaRequestId.Should().BeNull();
        history.Note.Should().BeNull();
        // OccurredAt phải được gán ngay khi khởi tạo (append-only, không có update sau đó).
        history.OccurredAt.Should().NotBe(default(DateTime));
    }

    [Fact]
    public void QuotaHistoryEventType_ShouldHaveExactlyEightValues()
    {
        var values = Enum.GetValues<QuotaHistoryEventType>();

        values.Should().BeEquivalentTo(new[]
        {
            QuotaHistoryEventType.Created,
            QuotaHistoryEventType.Cancelled,
            QuotaHistoryEventType.Approved,
            QuotaHistoryEventType.PartiallyApproved,
            QuotaHistoryEventType.Rejected,
            QuotaHistoryEventType.InitialGrant,
            QuotaHistoryEventType.TemporaryExpired,
            QuotaHistoryEventType.Escalated
        });
    }

    [Fact]
    public void Notification_DefaultValues_ShouldBeUnreadWithEmptyContent()
    {
        var notification = new Notification();

        notification.IsRead.Should().BeFalse();
        notification.ReadAt.Should().BeNull();
        notification.Title.Should().BeEmpty();
        notification.Content.Should().BeEmpty();
        notification.RelatedQuotaRequestId.Should().BeNull();
    }

    [Fact]
    public void NotificationChannel_ShouldHaveExactlyTwoValues()
    {
        var values = Enum.GetValues<NotificationChannel>();

        values.Should().BeEquivalentTo(new[]
        {
            NotificationChannel.InApp,
            NotificationChannel.Email
        });
    }

    [Fact]
    public void User_CreatedByUserId_ShouldDefaultToNull()
    {
        var user = new User();

        user.CreatedByUserId.Should().BeNull();
        user.CreatedByUser.Should().BeNull();
    }
}
