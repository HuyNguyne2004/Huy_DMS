using System;
using System.Linq;
using System.Threading.Tasks;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.UserLifecycle;

public class DataHandoverEngineRevokeTests
{
    private readonly Mock<ILogger<DataHandoverEngine>> _loggerMock = new();

    private DataHandoverEngine CreateEngine(Infrastructure.Persistence.AppDbContext context) =>
        new(context, _loggerMock.Object);

    [Fact]
    public async Task Revoke_Should_SetUserInactive_And_IncrementAuthVersion()
    {
        // Arrange (EARS-01)
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), Guid.NewGuid(), "dev@acme.com", "John", "Doe", "0900000001")
        {
            IsActive = true,
            AuthorizationVersion = 5
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);

        // Act
        var result = await engine.RevokeUserAccessAsync(user.Id, autoSaveChanges: true);

        // Assert
        var updatedUser = await context.Users.FirstAsync(u => u.Id == user.Id);
        updatedUser.IsActive.Should().BeFalse("Tài khoản phải bị vô hiệu hóa");
        updatedUser.AuthorizationVersion.Should().Be(6, "AuthorizationVersion phải tăng đúng 1 đơn vị để triệt tiêu Access Token cũ");
        result.UserId.Should().Be(user.Id);
    }

    [Fact]
    public async Task Revoke_Should_ReportZeroSessionsRevoked_SinceAuthServiceOwnsCredentials()
    {
        // SSO port: DMS no longer owns RefreshToken or EmailVerificationToken entities.
        // Session revocation is delegated to the Auth service.
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), Guid.NewGuid(), "dev2@acme.com", "Jane", "Doe", null);
        context.Users.Add(user);
        await context.SaveChangesAsync();
        var engine = CreateEngine(context);

        var result = await engine.RevokeUserAccessAsync(user.Id, autoSaveChanges: true);

        result.RevokedRefreshTokensCount.Should().Be(0, "Session revocation is owned by Auth service, not DMS");
        result.RevokedEmailTokensCount.Should().Be(0, "Email token revocation is owned by Auth service, not DMS");
    }

    [Fact]
    public async Task Revoke_Should_AbortPendingSessions_And_ReleaseReservations()
    {
        // Arrange (EARS-03 & EARS-04)
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), Guid.NewGuid(), "uploader@acme.com", "Tom", "Cat", null);
        context.Users.Add(user);

        // Upload sessions (1 Pending, 1 Completing, 1 Completed)
        var pendingSession = new FileUploadSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Status = FileUploadStatus.Pending,
            ReservedBytes = 1024 * 1024 * 50, // 50MB
            QuotaReservedBytes = 1024 * 1024 * 50
        };
        var completingSession = new FileUploadSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Status = FileUploadStatus.Completing,
            ReservedBytes = 1024 * 1024 * 20, // 20MB
            QuotaReservedBytes = 1024 * 1024 * 20
        };
        var completedSession = new FileUploadSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Status = FileUploadStatus.Completed,
            ReservedBytes = 0
        };
        context.FileUploadSessions.AddRange(pendingSession, completingSession, completedSession);

        // Quota reservation (1 Pending, 1 Committed)
        var pendingReservation = new QuotaReservation
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            State = QuotaReservationState.Pending,
            SizeBytes = 1024 * 1024 * 50
        };
        var committedReservation = new QuotaReservation
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            State = QuotaReservationState.Committed,
            SizeBytes = 1024 * 1024 * 100
        };
        context.QuotaReservations.AddRange(pendingReservation, committedReservation);

        await context.SaveChangesAsync();
        var engine = CreateEngine(context);

        // Act
        var result = await engine.RevokeUserAccessAsync(user.Id, autoSaveChanges: true);

        // Assert
        result.AbortedUploadSessionsCount.Should().Be(2, "Phải hủy 2 upload session Pending/Completing");
        result.ReleasedQuotaReservationsCount.Should().Be(1, "Phải giải phóng 1 quota reservation Pending");

        var updatedPendingSession = await context.FileUploadSessions.FirstAsync(s => s.Id == pendingSession.Id);
        updatedPendingSession.Status.Should().Be(FileUploadStatus.Failed);
        updatedPendingSession.ReservedBytes.Should().Be(0);
        updatedPendingSession.QuotaReservedBytes.Should().Be(0);

        var updatedReservation = await context.QuotaReservations.FirstAsync(r => r.Id == pendingReservation.Id);
        updatedReservation.State.Should().Be(QuotaReservationState.Released);
        updatedReservation.SizeBytes.Should().Be(0);

        var unaffectedSession = await context.FileUploadSessions.FirstAsync(s => s.Id == completedSession.Id);
        unaffectedSession.Status.Should().Be(FileUploadStatus.Completed, "Session đã hoàn tất không bị ảnh hưởng");
    }

    [Fact]
    public async Task Revoke_Should_ResetPersonalQuota_And_ReturnReclaimedBytes()
    {
        // Arrange (EARS-05)
        using var context = TestDbContextFactory.Create();
        var user = new User(Guid.NewGuid(), Guid.NewGuid(), "staff@acme.com", "Bob", "Builder", null);
        context.Users.Add(user);

        var userQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DepartmentId = user.DepartmentId,
            QuotaBytes = 10L * 1024 * 1024 * 1024, // 10GB
            UsedBytes = 3L * 1024 * 1024 * 1024    // 3GB
        };
        context.UserStorageQuotas.Add(userQuota);

        await context.SaveChangesAsync();
        var engine = CreateEngine(context);

        // Act
        var result = await engine.RevokeUserAccessAsync(user.Id, autoSaveChanges: true);

        // Assert
        result.ReclaimedQuotaBytes.Should().Be(10L * 1024 * 1024 * 1024, "Phải thu hồi toàn bộ 10GB hạn mức ban đầu");

        var updatedQuota = await context.UserStorageQuotas.FirstAsync(q => q.UserId == user.Id);
        updatedQuota.QuotaBytes.Should().Be(0, "Quota cá nhân của người nghỉ việc phải về 0");
        updatedQuota.UsedBytes.Should().Be(0, "UsedBytes cá nhân phải đặt về 0 để chuẩn bị bàn giao");
    }

    [Fact]
    public async Task Revoke_WhenUserNotFound_Should_ThrowArgumentException()
    {
        // Arrange (EARS-13)
        using var context = TestDbContextFactory.Create();
        var engine = CreateEngine(context);
        var nonExistentUserId = Guid.NewGuid();

        // Act & Assert
        var act = async () => await engine.RevokeUserAccessAsync(nonExistentUserId, autoSaveChanges: true);

        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage($"*{nonExistentUserId}*");
    }
}
