using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Commands.CancelQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota;

public class CancelQuotaRequestCommandTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();

    private static QuotaRequest SeedPendingRequest(AppDbContext context, Guid requesterId, Guid approverId)
    {
        var quotaRequest = new QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = requesterId,
            ApproverId = approverId,
            QuotaType = "Storage",
            CurrentQuotaBytes = 1L * 1024 * 1024 * 1024,
            RequestedAdditionalBytes = 1L * 1024 * 1024 * 1024,
            Reason = "Cần thêm dung lượng",
            Status = QuotaRequestStatus.Pending
        };
        context.QuotaRequests.Add(quotaRequest);
        context.SaveChanges();
        return quotaRequest;
    }

    [Fact]
    public async Task Handle_PendingRequest_CancelsSuccessfully_BR06()
    {
        using var context = TestDbContextFactory.Create();
        var requesterId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var quotaRequest = SeedPendingRequest(context, requesterId, approverId);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(requesterId);
        var handler = new CancelQuotaRequestCommandHandler(
            context, _currentUserServiceMock.Object, new QuotaFeatureGate(context, _currentUserServiceMock.Object));

        var result = await handler.Handle(new CancelQuotaRequestCommand(quotaRequest.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var updated = await context.QuotaRequests.FirstAsync(r => r.Id == quotaRequest.Id);
        updated.Status.Should().Be(QuotaRequestStatus.Cancelled);
        updated.DecidedByUserId.Should().Be(requesterId);
        updated.DecidedAt.Should().NotBeNull();

        var history = await context.QuotaHistories.FirstOrDefaultAsync(h => h.QuotaRequestId == quotaRequest.Id);
        history.Should().NotBeNull();
        history!.EventType.Should().Be(QuotaHistoryEventType.Cancelled);
    }

    [Fact]
    public async Task Handle_RequestNotPending_ReturnsFailure_E01()
    {
        using var context = TestDbContextFactory.Create();
        var requesterId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var quotaRequest = SeedPendingRequest(context, requesterId, approverId);
        quotaRequest.Status = QuotaRequestStatus.Approved;
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(requesterId);
        var handler = new CancelQuotaRequestCommandHandler(
            context, _currentUserServiceMock.Object, new QuotaFeatureGate(context, _currentUserServiceMock.Object));

        var result = await handler.Handle(new CancelQuotaRequestCommand(quotaRequest.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Chờ duyệt");
    }

    [Fact]
    public async Task Handle_RequesterIsNotOwner_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();
        var requesterId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var quotaRequest = SeedPendingRequest(context, requesterId, approverId);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());
        var handler = new CancelQuotaRequestCommandHandler(
            context, _currentUserServiceMock.Object, new QuotaFeatureGate(context, _currentUserServiceMock.Object));

        var result = await handler.Handle(new CancelQuotaRequestCommand(quotaRequest.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("không có quyền");
    }

    /// <summary>
    /// AppDbContext dùng riêng cho test: SaveChangesAsync luôn ném DbUpdateConcurrencyException,
    /// mô phỏng chính xác tình huống RowVersion đã bị người duyệt (T-19) thay đổi đồng thời.
    /// Lý do không dùng 2 DbContext InMemory thật trỏ cùng database: EF Core In-Memory provider
    /// KHÔNG thực sự enforce kiểm tra concurrency token (IsRowVersion) — đây là giới hạn đã biết
    /// của provider này, không phản ánh đúng hành vi SQL Server/MySQL thật. Dùng subclass override
    /// SaveChangesAsync để kiểm chứng đúng nhánh catch (DbUpdateConcurrencyException) trong handler
    /// mà không phụ thuộc vào giới hạn đó.
    /// </summary>
    private class ThrowsConcurrencyOnSaveDbContext : AppDbContext
    {
        public ThrowsConcurrencyOnSaveDbContext(DbContextOptions<AppDbContext> options, IDateTimeProvider dateTimeProvider)
            : base(options, dateTimeProvider)
        {
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => throw new DbUpdateConcurrencyException("Simulated concurrency conflict: RowVersion đã bị thay đổi bởi thao tác duyệt đồng thời.");
    }

    [Fact]
    public async Task Handle_ConcurrentModification_DbUpdateConcurrencyException_ReturnsFailure_NotThrows_BR06_E01()
    {
        // Chống race condition giữa Cancel (T-15) và Duyệt (T-19, chưa làm): khi RowVersion đã đổi
        // (người duyệt xử lý trước), SaveChangesAsync ném DbUpdateConcurrencyException. Handler phải
        // bắt được exception này (không để lộ ra ngoài) và trả Result.Failure với thông báo rõ ràng.
        var dbName = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var dateTimeProviderMock = new Mock<IDateTimeProvider>();
        dateTimeProviderMock.Setup(d => d.UtcNow).Returns(DateTime.UtcNow);

        var requesterId = Guid.NewGuid();
        var approverId = Guid.NewGuid();

        // Seed dữ liệu Pending bằng AppDbContext thường (SaveChangesAsync hoạt động bình thường).
        Guid requestId;
        using (var seedContext = new AppDbContext(options, dateTimeProviderMock.Object))
        {
            seedContext.Database.EnsureCreated();
            var seeded = SeedPendingRequest(seedContext, requesterId, approverId);
            requestId = seeded.Id;
        }

        // Context thật sự đưa vào handler: đọc dữ liệu bình thường, nhưng SaveChangesAsync bị ép
        // ném DbUpdateConcurrencyException để mô phỏng RowVersion đã đổi do xử lý đồng thời.
        using var context = new ThrowsConcurrencyOnSaveDbContext(options, dateTimeProviderMock.Object);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(requesterId);
        var handler = new CancelQuotaRequestCommandHandler(
            context, _currentUserServiceMock.Object, new QuotaFeatureGate(context, _currentUserServiceMock.Object));

        CleanArchCqrs.Application.Common.Models.Result? result = null;
        Func<Task> act = async () => result = await handler.Handle(new CancelQuotaRequestCommand(requestId), CancellationToken.None);

        await act.Should().NotThrowAsync();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("đã được xử lý trước");
    }
}
