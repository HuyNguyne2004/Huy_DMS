using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
namespace CleanArchCqrs.Tests.Common;
public sealed class FileMutationFixture
{
    // The InMemory provider has no ExecuteUpdate. MySQL counter semantics are covered
    // by QuotaWriterIntegrationTests; this adapter keeps lifecycle tests focused.
    private sealed class InMemoryQuotaReleaseWriter(AppDbContext db) : IQuotaReleaseWriter
    {
        public Task ReleaseAsync(FileEntry file, CancellationToken ct)
        {
            var tenant = db.Tenants.Single(t => t.Id == file.TenantId);
            tenant.StorageUsedBytes = Math.Max(0, tenant.StorageUsedBytes - file.SizeBytes);
            var departmentId = file.OwningDepartmentId ?? file.DepartmentId
                ?? db.Users.Single(u => u.Id == file.OwnerId).DepartmentId;
            if (departmentId.HasValue)
            {
                var department = db.Departments.SingleOrDefault(d => d.TenantId == file.TenantId && d.Id == departmentId);
                if (department is not null) department.UsedBytes = Math.Max(0, department.UsedBytes - file.SizeBytes);
            }
            var quota = db.UserStorageQuotas.SingleOrDefault(q => q.UserId == file.OwnerId);
            if (quota is not null) quota.UsedBytes = Math.Max(0, quota.UsedBytes - file.SizeBytes);
            if (file.StorageProviderId.HasValue)
            {
                var provider = db.StorageProviders.SingleOrDefault(p => p.Id == file.StorageProviderId);
                if (provider is not null) provider.UsedCapacityBytes = Math.Max(0, provider.UsedCapacityBytes - file.SizeBytes);
            }
            return Task.CompletedTask;
        }
    }
    public AppDbContext Db { get; }
    public User User { get; }
    public Guid SessionId { get; } = Guid.NewGuid();
    public FileMutationService Service { get; }
    public Func<Task>? BeforePersist;
    public bool SessionBlocked;
    public string Generation = "g";
    public HashSet<string> Roles = new() { "TenantAdmin" };
    private static readonly DateTimeOffset SessionExpiresAt = DateTimeOffset.UtcNow.AddHours(1);
    public FileMutationFixture(AppDbContext db, User? user = null, CleanArchCqrs.Application.Features.Drive.Services.IDepartmentSharedLinkCleaner? linkCleaner = null)
    {
        Db = db; User = user ?? new User(Guid.NewGuid(), null, "acl@example.test", "Acl", "Test", null);
        if (user is null) { db.Tenants.Add(new() { Id = User.TenantId!.Value, Name = "Test", Code = Guid.NewGuid().ToString("N") }); db.Users.Add(User); }
        db.SaveChanges();
        var resolver = new Mock<IFileAccessContextResolver>(); resolver.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new FileAccessContext(new(User.Id, SessionId), User.TenantId!.Value));
        resolver.Setup(r => r.ResolveContextForMutationReceiptAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new FileAccessContext(new(User.Id, SessionId), User.TenantId!.Value));
        var snapshots = new Mock<IAccessSnapshotStore>(); snapshots.Setup(s => s.ReadAsync(It.IsAny<ActorIdentity>(), It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(new AccessEvaluationInput(new(User.Id, User.TenantId, null, true, User.AuthorizationVersion, Roles, new HashSet<string> { "file.read", "file.delete", "file.share", "department.manage", "user.manage" }), new(SessionId, User.Id, !SessionBlocked, SessionExpiresAt, 1, true), null, Array.Empty<ShareGrant>(), new[] { new ScopeAccessSnapshot("dms:scope:global", db.AuthorizationScopes.AsNoTracking().SingleOrDefault(s => s.ScopeKey == "global")?.Version ?? 0, false, true) }, true, DateTimeOffset.UtcNow, Generation, new("none", null)) { Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1) }));
        var coordinator = new Mock<IAuthorizationMutationCoordinator>(); coordinator.Setup(c => c.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(), It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>())).Returns(async (MutationRequest request, Guid actor, Func<CancellationToken, Task> persist, CancellationToken ct) =>
        {
            if (BeforePersist is not null) await BeforePersist(); await persist(ct); var scope = db.AuthorizationScopes.SingleOrDefault(s => s.ScopeKey == "global"); if (scope is null) { scope = new() { ScopeKey = "global" }; db.AuthorizationScopes.Add(scope); }
            scope.Version++;
            var operation = new AuthorizationOperation { InitiatedByUserId = actor, ScopeKey = request.ScopeKey, IdempotencyKey = request.IdempotencyKey, PayloadHash = request.PayloadHash, Version = scope.Version, Status = AuthorizationOperationStatus.Applied }; db.AuthorizationOperations.Add(operation); await db.SaveChangesAsync(ct); return new MutationReceipt(operation.Id, operation.Version, operation.Status);
        });
        var deptAuthMock = new Mock<IDepartmentAuthority>();
        deptAuthMock.Setup(m => m.GetInterimDepartmentIdsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Guid>());
        var acl = new FileAclQuery(db, deptAuthMock.Object); var evaluator = new AccessPolicyEvaluator();
        var storageServiceMock = new Mock<IStorageService>();
        storageServiceMock.Setup(s => s.MoveItemAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        StorageServiceMock = storageServiceMock;
        var storageFactoryMock = new Mock<IStorageServiceFactory>();
        storageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(storageServiceMock.Object);
        var externalFolderServiceMock = new Mock<IExternalFolderService>();
        externalFolderServiceMock.Setup(e => e.FindAsync(It.IsAny<Guid>(), It.IsAny<StorageNode>(), It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);
        ExternalFolderServiceMock = externalFolderServiceMock;
        Service = new(db, resolver.Object, snapshots.Object, new FileAccessService(snapshots.Object, acl, evaluator), acl, evaluator, coordinator.Object, new InMemoryQuotaReleaseWriter(db), storageFactoryMock.Object, externalFolderServiceMock.Object, Moq.Mock.Of<CleanArchCqrs.Application.Features.SystemAdmin.Services.IStorageProviderAlertMonitor>(), Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<FileMutationService>.Instance, new Mock<IHandoverLockGuard>().Object, linkCleaner);
    }
    public Mock<IStorageService> StorageServiceMock { get; private set; } = default!;
    public Mock<IExternalFolderService> ExternalFolderServiceMock { get; private set; } = default!;
}
