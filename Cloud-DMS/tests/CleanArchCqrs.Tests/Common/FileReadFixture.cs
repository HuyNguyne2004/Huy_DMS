using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Features.Departments.Services;
using Moq;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
namespace CleanArchCqrs.Tests.Common;
public sealed class FileReadFixture
{
    public IFileAccessContextResolver Resolver { get; }
    public IFileAccessService Access { get; }
    public IAccessSnapshotStore Snapshots { get; }
    public FileReadFixture(AppDbContext db, Mock<ICurrentUserService> current)
    {
        var id = current.Object.UserId ?? Guid.NewGuid();
        var user = db.Users.Find(id);
        if (user is null) { user = new User(current.Object.TenantId, current.Object.DepartmentId, $"{id:N}@example.test", "A", "B", null) { Id = id }; db.Users.Add(user); }
        var sessionId = Guid.NewGuid();
        var sessionExpiresAt = DateTimeOffset.UtcNow.AddHours(1);
        db.SaveChanges();
        current.Setup(x => x.UserId).Returns(id); current.Setup(x => x.SessionId).Returns(sessionId); current.Setup(x => x.IsAuthenticated).Returns(true);
        var snapshots = new Mock<IAccessSnapshotStore>();
        snapshots.Setup(s => s.ReadAsync(It.IsAny<ActorIdentity>(), It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(new AccessEvaluationInput(new(id, user.TenantId, user.DepartmentId, true, user.AuthorizationVersion, new HashSet<string>(), new HashSet<string> { "file.read", "file.upload", "file.update" }), new(sessionId, id, true, sessionExpiresAt, 1, true), null, [], [new("dms:scope:global", 0, false, true)], true, DateTimeOffset.UtcNow, "fixture", new("none", null)) { Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1) }));
        Snapshots = snapshots.Object;
        Resolver = new FileAccessContextResolver(current.Object, db, Snapshots);
        var deptAuthMock = new Mock<IDepartmentAuthority>();
        deptAuthMock.Setup(m => m.GetInterimDepartmentIdsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Guid>());
        Access = new FileAccessService(Snapshots, new FileAclQuery(db, deptAuthMock.Object), new AccessPolicyEvaluator());
    }
}
