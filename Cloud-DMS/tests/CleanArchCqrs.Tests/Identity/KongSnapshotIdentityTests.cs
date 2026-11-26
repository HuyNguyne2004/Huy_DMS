using CleanArchCqrs.API.Authentication;
using CleanArchCqrs.API.Services;
using CleanArchCqrs.Application.Common.Authorization;
using Microsoft.AspNetCore.Http;
using Moq;

namespace CleanArchCqrs.Tests.Identity;

/// <summary>
/// Verifies that CurrentUserService reads identity claims exclusively from the
/// Kong-injected AccessEvaluationInput snapshot stored in HttpContext.Items,
/// and NOT from the database.  This is the Plan-1 contract: DMS is stateless
/// with respect to auth — Kong is the single authority for the current caller.
/// </summary>
public sealed class KongSnapshotIdentityTests
{
    private static IHttpContextAccessor BuildAccessor(AccessEvaluationInput? snapshot)
    {
        var ctx = new DefaultHttpContext();
        if (snapshot is not null)
            ctx.Items[KongTokenAuthenticationHandler.SnapshotItem] = snapshot;

        // Simulate the KongToken auth scheme being active on the principal
        var identity = new System.Security.Claims.ClaimsIdentity(
            [],
            KongTokenAuthenticationHandler.SchemeName);
        ctx.User = new System.Security.Claims.ClaimsPrincipal(identity);

        var mock = new Mock<IHttpContextAccessor>();
        mock.Setup(a => a.HttpContext).Returns(ctx);
        return mock.Object;
    }

    private static AccessEvaluationInput BuildSnapshot(
        Guid userId, Guid sessionId, Guid tenantId, string[] roles, string[] permissions)
    {
        var userSnap = new UserAccessSnapshot(
            userId, tenantId, null, true, 1,
            new HashSet<string>(roles),
            new HashSet<string>(permissions),
            "alice@example.com");

        var sessionSnap = new SessionAccessSnapshot(
            sessionId, userId, true, DateTimeOffset.UtcNow.AddHours(1), 1, true);

        return new AccessEvaluationInput(
            userSnap, sessionSnap, null, [], [],
            SnapshotsComplete: true,
            DateTimeOffset.UtcNow, "v1",
            new AuthorizationTarget("none", null));
    }

    [Fact]
    public void KongSnapshotPrincipalRetainsSessionIdentity()
    {
        // Arrange — build an in-memory snapshot; NO database is used in this test.
        var userId    = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var tenantId  = Guid.NewGuid();

        var snapshot = BuildSnapshot(
            userId, sessionId, tenantId,
            roles:       ["TenantAdmin", "Employee"],
            permissions: ["file.read", "file.write"]);

        var sut = new CurrentUserService(BuildAccessor(snapshot));

        // Act + Assert: identity comes from snapshot, never from a DB query.
        sut.IsAuthenticated.Should().BeTrue();
        sut.UserId.Should().Be(userId);
        sut.SessionId.Should().Be(sessionId);
        sut.TenantId.Should().Be(tenantId);
        sut.Email.Should().Be("alice@example.com");

        sut.Roles.Should().Contain("TenantAdmin");
        sut.Roles.Should().Contain("Employee");
        sut.Permissions.Should().Contain("file.read");
        sut.Permissions.Should().Contain("file.write");
    }

    [Fact]
    public void MissingSnapshot_IsNotAuthenticated()
    {
        // Verify that without a snapshot in Items the service reports not authenticated.
        var sut = new CurrentUserService(BuildAccessor(null));

        sut.IsAuthenticated.Should().BeFalse();
        sut.UserId.Should().BeNull();
    }
}
