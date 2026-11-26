using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Tests for Task 7: GetSessionAsync, ListPendingAsync, ResumeSessionAsync (spec 5.8).
/// </summary>
public sealed class UploadSessionStatusTests
{
    private static readonly long LargeSize = LargeUploadPolicy.LargeFileThresholdBytes + 1;

    private static LargeUploadOptions DefaultOptions() => new()
    {
        Upload = new LargeUploadOptions.UploadSettings
        {
            SessionIdleTimeout = TimeSpan.FromHours(24),
            SessionMaxLifetime = TimeSpan.FromDays(7),
            MaxStorageBytes = 268_435_456_000L,
            MaxStagingBytesPerProvider = 1_099_511_627_776L,
            S3PartConcurrency = 4
        }
    };

    /// <summary>
    /// Seeds a large file upload session in Pending state directly into the DB.
    /// </summary>
    private static FileUploadSession SeedSession(
        CleanArchCqrs.Infrastructure.Persistence.AppDbContext ctx,
        Guid userId, Guid tenantId, Guid providerId,
        bool isLargeFile = true,
        FileUploadStatus status = FileUploadStatus.Pending,
        string multipartUploadId = "upload-id-test",
        DateTimeOffset? lastActivityAt = null,
        DateTimeOffset? absoluteExpiresAt = null,
        DateTimeOffset? providerSessionExpiresAt = null,
        long reportedBytes = 0,
        int partSizeBytes = 8_388_608,
        int totalParts = 10)
    {
        var now = DateTimeOffset.UtcNow;
        var session = new FileUploadSession
        {
            TenantId = tenantId,
            UserId = userId,
            QuotaUserId = userId,
            FileId = Guid.NewGuid(),
            DocumentVersion = 1,
            ProviderId = providerId,
            ObjectKey = $"objects/{tenantId:N}/{Guid.NewGuid():N}",
            MultipartUploadId = multipartUploadId,
            FileName = "large-test-file.bin",
            ReservedBytes = LargeSize,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            RequestHash = "hash",
            Status = status,
            ExpiresAt = now.AddHours(24),
            AbsoluteExpiresAt = absoluteExpiresAt ?? now.AddDays(7),
            LastActivityAt = lastActivityAt ?? now,
            ProviderSessionExpiresAt = providerSessionExpiresAt,
            IsLargeFile = isLargeFile,
            PartSizeBytes = partSizeBytes,
            TotalParts = totalParts,
            ReportedUploadedBytes = reportedBytes,
            QuotaAllocationId = null
        };
        ctx.FileUploadSessions.Add(session);
        ctx.SaveChanges();
        return session;
    }

    // ── GetSession_S3_ReturnsCompletedPartNumbersFromProvider ─────────────────

    [Fact]
    public async Task GetSession_S3_ReturnsCompletedPartNumbersFromProvider()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (provider, tenant, dept, user, _) = LargeUploadTestHarness.Seed(ctx, providerType: StorageProviderType.S3);
        harness.SetupCurrentUser(user, tenant, dept);

        // S3 provider: GetProgressAsync returns parts [1, 2, 3]
        var parts = new[] { new MultipartPart(1, "etag1"), new MultipartPart(3, "etag3"), new MultipartPart(2, "etag2") };
        harness.SetupStorage(resolvedSizeBytes: LargeSize / 2, progressParts: parts);

        var session = SeedSession(ctx, user.Id, tenant.Id, provider.Id);

        var svc = harness.BuildService(ctx);
        var dto = await svc.GetSessionAsync(session.Id, CancellationToken.None);

        dto.SessionId.Should().Be(session.Id);
        dto.Protocol.Should().Be("S3Multipart");
        dto.CompletedPartNumbers.Should().BeEquivalentTo(new[] { 1, 2, 3 }, o => o.WithStrictOrdering());
        dto.Status.Should().Be("Pending");
    }

    // ── GetSession_Google_ReturnsReceivedBytesFromProvider ────────────────────

    [Fact]
    public async Task GetSession_Google_ReturnsReceivedBytesFromProvider()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (provider, tenant, dept, user, _) = LargeUploadTestHarness.Seed(ctx, providerType: StorageProviderType.GoogleDrive);
        harness.SetupCurrentUser(user, tenant, dept);

        long expectedReceived = LargeSize / 3;
        harness.SetupStorage(resolvedSizeBytes: expectedReceived, progressParts: Array.Empty<MultipartPart>());

        var session = SeedSession(ctx, user.Id, tenant.Id, provider.Id,
            multipartUploadId: "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&upload_id=test");

        var svc = harness.BuildService(ctx);
        var dto = await svc.GetSessionAsync(session.Id, CancellationToken.None);

        dto.Protocol.Should().Be("ResumableUri");
        dto.ReceivedBytes.Should().Be(expectedReceived);
        dto.CompletedPartNumbers.Should().BeEmpty();
    }

    // ── GetSession_OtherUsersSession_Unauthorized ─────────────────────────────

    [Fact]
    public async Task GetSession_OtherUsersSession_Unauthorized()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (provider, tenant, dept, owner, _) = LargeUploadTestHarness.Seed(ctx, providerType: StorageProviderType.S3);

        // A different user in the same tenant
        var otherUser = new User(tenant.Id, dept.Id, $"other-{Guid.NewGuid():N}@test.example", "Other", "User", null);
        var otherRole = new CleanArchCqrs.Domain.Entities.Role { Id = Guid.NewGuid(), Name = "Employee" };
        ctx.Users.Add(otherUser);
        ctx.Roles.Add(otherRole);
        ctx.UserRoles.Add(new CleanArchCqrs.Domain.Entities.UserRole { Id = Guid.NewGuid(), UserId = otherUser.Id, RoleId = otherRole.Id });
        ctx.SaveChanges();

        // Session belongs to 'owner', but current user is 'otherUser'
        var session = SeedSession(ctx, owner.Id, tenant.Id, provider.Id);
        harness.SetupCurrentUser(otherUser, tenant, dept);
        harness.SetupStorage();

        var svc = harness.BuildService(ctx);
        var act = () => svc.GetSessionAsync(session.Id, CancellationToken.None);

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    // ── GetSession_Expired_ReturnsExpiredStatusNot500 (Review Focus 4) ────────

    [Fact]
    public async Task GetSession_Expired_ReturnsExpiredStatusNot500()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (provider, tenant, dept, user, _) = LargeUploadTestHarness.Seed(ctx, providerType: StorageProviderType.S3);
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage();

        // Session where LastActivityAt + idleTimeout is in the past → effectively expired
        var pastActivity = DateTimeOffset.UtcNow.AddHours(-25); // older than 24h idle timeout
        var session = SeedSession(ctx, user.Id, tenant.Id, provider.Id,
            lastActivityAt: pastActivity,
            absoluteExpiresAt: DateTimeOffset.UtcNow.AddDays(7) // absolute still valid
        );

        var opts = Options.Create(DefaultOptions());
        var svc = harness.BuildService(ctx);

        // Must NOT throw — expired session returns Status = "Expired" in DTO
        var dto = await svc.GetSessionAsync(session.Id, CancellationToken.None);
        dto.Status.Should().Be("Expired");
    }

    // ── ListPending_OnlyLargeSessionsOfCaller ─────────────────────────────────

    [Fact]
    public async Task ListPending_OnlyLargeSessionsOfCaller()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (provider, tenant, dept, user, _) = LargeUploadTestHarness.Seed(ctx, providerType: StorageProviderType.S3);
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage();

        // Another user in same tenant
        var otherUser = new User(tenant.Id, dept.Id, $"other-{Guid.NewGuid():N}@test.example", "Other", "User2", null);
        var otherRole = new CleanArchCqrs.Domain.Entities.Role { Id = Guid.NewGuid(), Name = "Employee" };
        ctx.Users.Add(otherUser);
        ctx.Roles.Add(otherRole);
        ctx.UserRoles.Add(new CleanArchCqrs.Domain.Entities.UserRole { Id = Guid.NewGuid(), UserId = otherUser.Id, RoleId = otherRole.Id });
        ctx.SaveChanges();

        // Caller's large file session (should be included)
        var callerLarge = SeedSession(ctx, user.Id, tenant.Id, provider.Id, isLargeFile: true);
        // Other user's large session (should NOT be included)
        SeedSession(ctx, otherUser.Id, tenant.Id, provider.Id, isLargeFile: true);
        // Caller's small (non-large) session (should NOT be included)
        SeedSession(ctx, user.Id, tenant.Id, provider.Id, isLargeFile: false);

        var svc = harness.BuildService(ctx);
        var list = await svc.ListPendingAsync(CancellationToken.None);

        list.Should().HaveCount(1);
        list[0].SessionId.Should().Be(callerLarge.Id);
        // No cloud call: CompletedPartNumbers must be empty
        list[0].CompletedPartNumbers.Should().BeEmpty();
        // ReceivedBytes comes from ReportedUploadedBytes (0 in seed)
        list[0].ReceivedBytes.Should().Be(0);
    }

    // ── Resume_ReturnsDirectUrlOnlyToOwner ────────────────────────────────────

    [Fact]
    public async Task Resume_ReturnsDirectUrlOnlyToOwner()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (provider, tenant, dept, owner, _) = LargeUploadTestHarness.Seed(ctx, providerType: StorageProviderType.GoogleDrive);
        harness.SetupCurrentUser(owner, tenant, dept);
        harness.SetupStorage();

        const string resumableUrl = "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&upload_id=abc123";
        var session = SeedSession(ctx, owner.Id, tenant.Id, provider.Id,
            multipartUploadId: resumableUrl);

        var svc = harness.BuildService(ctx);
        var dto = await svc.ResumeSessionAsync(session.Id, CancellationToken.None);

        dto.DirectUploadUrl.Should().Be(resumableUrl);
        dto.Protocol.Should().Be("ResumableUri");
        dto.PartSizeBytes.Should().Be(session.PartSizeBytes);

        // A different user (non-owner) should get Unauthorized
        var otherUser = new User(tenant.Id, dept.Id, $"other-{Guid.NewGuid():N}@test.example", "Other", "User3", null);
        var otherRole = new CleanArchCqrs.Domain.Entities.Role { Id = Guid.NewGuid(), Name = "Employee" };
        ctx.Users.Add(otherUser);
        ctx.Roles.Add(otherRole);
        ctx.UserRoles.Add(new CleanArchCqrs.Domain.Entities.UserRole { Id = Guid.NewGuid(), UserId = otherUser.Id, RoleId = otherRole.Id });
        ctx.SaveChanges();

        harness.SetupCurrentUser(otherUser, tenant, dept);
        var svc2 = harness.BuildService(ctx);
        var act = () => svc2.ResumeSessionAsync(session.Id, CancellationToken.None);
        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }
}
