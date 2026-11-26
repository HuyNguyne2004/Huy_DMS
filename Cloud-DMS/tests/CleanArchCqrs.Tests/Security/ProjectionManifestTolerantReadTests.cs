using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Security;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Security;

/// <summary>
/// Manifest cũ trong Redis có thể hỏng (header còn nhưng shard đã mất) và recovery đọc nó TRƯỚC khi
/// kịp ghi manifest mới — nên nếu coi đó là lỗi chí tử thì recovery không bao giờ tự sửa được và
/// hệ thống khóa chết vĩnh viễn (503 "Hệ thống xác thực chưa sẵn sàng" lặp mỗi 5 giây).
/// </summary>
public class ProjectionManifestTolerantReadTests
{
    private const string Key = "dms:projection:manifest:global";
    private const string Hash = "9fb1707c7fe638ab23bab1200374e54ad288d4cb53835ca0fe23d63bff385df2";

    private sealed class StubRedis(string response) : ISecurityRedisMaintenance
    {
        public Task<string> ExecuteAsync(string scriptName, IReadOnlyList<string> keys,
            IReadOnlyList<string> args, CancellationToken ct) => Task.FromResult(response);
    }

    // Đúng trạng thái đã gặp: header trỏ tới shard không tồn tại → script trả invalid.
    [Fact]
    public async Task TryReadAsync_InvalidManifest_ReturnsNullInsteadOfThrowing()
    {
        var redis = new StubRedis("""{"invalid":true}""");

        var result = await ProjectionManifest.TryReadAsync(redis, Key, CancellationToken.None);

        result.Should().BeNull();
    }

    // ReadAsync giữ nguyên hợp đồng nghiêm ngặt cho nơi cần phát hiện hỏng.
    [Fact]
    public async Task ReadAsync_InvalidManifest_StillThrows()
    {
        var redis = new StubRedis("""{"invalid":true}""");

        await Assert.ThrowsAsync<SecurityUnavailableException>(
            () => ProjectionManifest.ReadAsync(redis, Key, CancellationToken.None));
    }

    [Fact]
    public async Task TryReadAsync_MissingManifest_ReturnsEmpty()
    {
        var redis = new StubRedis("""{"invalid":false,"hash":"empty","keys":[],"count":0,"nextOffset":0}""");

        var result = await ProjectionManifest.TryReadAsync(redis, Key, CancellationToken.None);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task TryReadAsync_ValidManifest_ReturnsKeys()
    {
        var redis = new StubRedis(
            $"{{\"invalid\":false,\"hash\":\"{Hash}\",\"keys\":[\"dms:user:a\",\"dms:user:b\"],\"count\":2,\"nextOffset\":2}}");

        var result = await ProjectionManifest.TryReadAsync(redis, Key, CancellationToken.None);

        result.Should().Equal("dms:user:a", "dms:user:b");
    }
}
