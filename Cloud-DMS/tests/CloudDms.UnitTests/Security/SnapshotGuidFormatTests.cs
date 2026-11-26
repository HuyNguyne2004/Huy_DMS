using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Security;
using FluentAssertions;
using Xunit;

namespace CloudDms.UnitTests.Security;

/// <summary>
/// Phía Auth ghi GUID vào Redis theo định dạng "N" (32 ký tự hex, không dấu gạch) cho
/// auth:session:* và auth:identity:*, trong khi phía DMS ghi dạng "D" (có dấu gạch) cho dms:*.
/// System.Text.Json chỉ chấp nhận dạng "D" khi đọc vào kiểu Guid, nên bất kỳ GUID dạng "N"
/// cũng làm RedisAccessSnapshotStore ném SecurityUnavailableException → toàn bộ luồng
/// upload/share/quota trả HTTP 503. Các test này chốt lại việc đọc phải chấp nhận cả hai dạng.
/// </summary>
public class SnapshotGuidFormatTests
{
    private const string Generation = "9a0f27f8b46d4a05bfd4d38c0b6ff098";
    private const string ServerRunId = "faf482b9e15b8da0ea0cd09c12013f0ea7e8ca7b";
    private static readonly Guid UserId = new("a1b2c3d4-0000-0000-0000-000000000001");
    private static readonly Guid SessionId = new("ef25a667-fdd1-42ee-82c6-262b7fa2b5e3");

    [Fact]
    public async Task ReadAsync_SessionUserIdInDashlessFormat_IsAccepted()
    {
        var store = CreateStore(BuildEnvelope(sessionUserId: UserId.ToString("N")));

        var input = await store.ReadAsync(
            new ActorIdentity(UserId, SessionId),
            new AuthorizationTarget("none", null),
            CancellationToken.None);

        input.Session.Should().NotBeNull();
        input.Session!.UserId.Should().Be(UserId);
        input.SnapshotsComplete.Should().BeTrue();
    }

    [Fact]
    public async Task ReadAsync_SessionUserIdInDashedFormat_IsStillAccepted()
    {
        var store = CreateStore(BuildEnvelope(sessionUserId: UserId.ToString("D")));

        var input = await store.ReadAsync(
            new ActorIdentity(UserId, SessionId),
            new AuthorizationTarget("none", null),
            CancellationToken.None);

        input.Session!.UserId.Should().Be(UserId);
        input.SnapshotsComplete.Should().BeTrue();
    }

    [Fact]
    public async Task ReadAsync_SessionUserIdNotAGuid_StillFailsClosed()
    {
        var store = CreateStore(BuildEnvelope(sessionUserId: "not-a-guid"));

        await Assert.ThrowsAsync<SecurityUnavailableException>(() => store.ReadAsync(
            new ActorIdentity(UserId, SessionId),
            new AuthorizationTarget("none", null),
            CancellationToken.None));
    }

    private static RedisAccessSnapshotStore CreateStore(string envelopeJson) =>
        new(new StubSecurityRedis(envelopeJson), new StubReadiness());

    /// <summary>Dựng lại đúng hình dạng JSON mà script evaluate-access.lua trả về.</summary>
    private static string BuildEnvelope(string sessionUserId)
    {
        // dms:user:* — phía DMS ghi, GUID dạng "D".
        var userJson = JsonSerializer.Serialize(new
        {
            userId = UserId.ToString("D"),
            tenantId = (string?)null,
            departmentId = (string?)null,
            isActive = true,
            version = 1,
            roles = new[] { "SystemAdmin" },
            permissions = new[] { "file.upload" },
            complete = true,
            email = "sysadmin@local.com",
            schemaVersion = 1
        });

        // auth:session:* — phía Auth ghi, GUID dạng "N".
        var sessionJson = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            userId = sessionUserId,
            sessionId = SessionId.ToString("N"),
            active = true,
            blocked = false,
            absoluteExpiresAt = "2026-11-19T11:00:40.8583140+00:00",
            version = 1,
            sessionGeneration = 1,
            complete = true
        });

        // auth:identity:* — phía Auth ghi, GUID dạng "N".
        var identityJson = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            userId = UserId.ToString("N"),
            active = true,
            ready = true,
            identityVersion = 1,
            sessionGeneration = 1,
            complete = true
        });

        var scopesJson = JsonSerializer.Serialize(new[]
        {
            new { key = "dms:scope:global", version = 0, isUpdating = false, complete = true }
        });

        return JsonSerializer.Serialize(new
        {
            securityReady = true,
            snapshotsComplete = true,
            isScopeUpdating = false,
            serverTimeUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            generation = Generation,
            userJson,
            sessionJson,
            resourceJson = (string?)null,
            grantJson = (string?)null,
            identityJson,
            scopesJson
        });
    }

    private sealed class StubSecurityRedis(string envelopeJson) : ISecurityRedis
    {
        public Task<string> ExecuteAsync(string scriptName, IReadOnlyList<string> keys,
            IReadOnlyList<string> args, CancellationToken cancellationToken) =>
            Task.FromResult(envelopeJson);
    }

    private sealed class StubReadiness : ISecurityReadiness
    {
        public Task<string> GetCurrentServerRunIdAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ServerRunId);

        public Task<string> AssertReadyAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Generation);

        public Task SetReadyAsync(string generation, string serverRunId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
