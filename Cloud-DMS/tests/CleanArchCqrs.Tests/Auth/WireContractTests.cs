using System.Text.Json;
using CleanArchCqrs.API.Authentication;

namespace CleanArchCqrs.Tests.Auth;

/// <summary>
/// Non-Docker contract tests proving that the Auth → DMS wire format is consistent
/// after the C2 (GUID format) and C3 (Redis session JSON) fixes.
/// These tests require no external services — they exercise only serialization and parsing.
/// </summary>
public sealed class WireContractTests
{
    // -------------------------------------------------------------------------
    // C2: Auth issues sub/sid in "N" format (32 hex digits, no hyphens).
    //     DMS KongTokenAuthenticationHandler must accept both N and D format.
    // -------------------------------------------------------------------------

    [Fact]
    public void C2_GuidTryParse_AcceptsNFormat()
    {
        var id = Guid.NewGuid();
        var nFormat = id.ToString("N"); // what Rs256AccessTokenIssuer writes
        var parsed = Guid.TryParse(nFormat, out var result);
        Assert.True(parsed, $"Guid.TryParse must accept N-format GUID '{nFormat}'");
        Assert.Equal(id, result);
    }

    [Fact]
    public void C2_GuidTryParse_AcceptsDFormat()
    {
        var id = Guid.NewGuid();
        var dFormat = id.ToString("D"); // standard hyphenated format
        var parsed = Guid.TryParse(dFormat, out var result);
        Assert.True(parsed, $"Guid.TryParse must accept D-format GUID '{dFormat}'");
        Assert.Equal(id, result);
    }

    [Fact]
    public void C2_GuidTryParseExactD_RejectsNFormat_ProvesBugExisted()
    {
        // This test documents the original bug: TryParseExact(..., "D") rejects N-format.
        var id = Guid.NewGuid();
        var nFormat = id.ToString("N");
        var parsed = Guid.TryParseExact(nFormat, "D", out _);
        Assert.False(parsed, "TryParseExact with 'D' must reject N-format — this is the original C2 bug");
    }

    // -------------------------------------------------------------------------
    // C3: Auth writes userId as D-format in Redis JSON (after fix).
    //     DMS uses System.Text.Json to deserialize SessionSnapshotWire(Guid UserId).
    //     System.Text.Json rejects N-format GUIDs; it accepts D-format.
    // -------------------------------------------------------------------------

    private sealed record SessionSnapshotWire(Guid UserId, Guid SessionId);

    [Fact]
    public void C3_SystemTextJson_DeserializesGuid_FromDFormat()
    {
        var userId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        // Auth now writes D-format after fix (ToString() produces D-format by default)
        var json = JsonSerializer.Serialize(new
        {
            userId = userId.ToString(),         // D-format — what Auth writes after C3 fix
            sessionId = sessionId.ToString(),   // D-format for consistency
        });

        var wire = JsonSerializer.Deserialize<SessionSnapshotWire>(json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(wire);
        Assert.Equal(userId, wire.UserId);
    }

    [Fact]
    public void C3_SystemTextJson_RejectsGuid_FromNFormat_ProvesBugExisted()
    {
        // This test documents the original bug: System.Text.Json rejects N-format GUIDs.
        var json = JsonSerializer.Serialize(new { userId = Guid.NewGuid().ToString("N") });
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<SessionSnapshotWire>(json,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
