using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Shared test harness for large upload tests (CompletionObjectResolutionTests).
/// Follows the BuildService/Seed/SetupStorage pattern of MultipartReplaceQuotaTests.
/// </summary>
public sealed class LargeUploadTestHarness : IDisposable
{
    public readonly Mock<ICurrentUserService> CurrentUserMock = new();
    public readonly Mock<IStorageServiceFactory> StorageFactoryMock = new();
    public readonly IConfiguration Configuration;

    public LargeUploadTestHarness()
    {
        Configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
    }

    public MultipartUploadService BuildService(AppDbContext context)
    {
        var security = new FileReadFixture(context, CurrentUserMock);
        var driveAccess = new DriveAccessService(CurrentUserMock.Object, context,
            new Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var uploadAuth = new UploadAuthorization(context, security.Resolver, security.Snapshots,
            new FileAclQuery(context), security.Access, new AccessPolicyEvaluator(), driveAccess);
        var quota = new UploadQuota(context);

        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        coordinatorMock.Setup(c => c.ExecuteAsync(
                It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<MutationRequest, Guid, Func<CancellationToken, Task>, CancellationToken>(
                async (req, uid, work, ct) =>
                {
                    // Check idempotency: if already committed, return existing
                    var existing = await context.AuthorizationOperations.AsNoTracking()
                        .FirstOrDefaultAsync(o => o.ScopeKey == req.ScopeKey && o.IdempotencyKey == req.IdempotencyKey, ct);
                    if (existing != null)
                        return new MutationReceipt(existing.Id, existing.Version, existing.Status);

                    await work(ct);
                    var op = new AuthorizationOperation
                    {
                        Id = Guid.NewGuid(),
                        ScopeKey = req.ScopeKey,
                        IdempotencyKey = req.IdempotencyKey,
                        PayloadHash = req.PayloadHash,
                        Version = 1,
                        Status = AuthorizationOperationStatus.Applied,
                        CommittedAt = DateTimeOffset.UtcNow,
                        InitiatedByUserId = uid
                    };
                    context.AuthorizationOperations.Add(op);
                    await context.SaveChangesAsync(ct);
                    return new MutationReceipt(op.Id, op.Version, op.Status);
                });

        return new MultipartUploadService(context, uploadAuth, quota, StorageFactoryMock.Object,
            coordinatorMock.Object, Configuration, driveAccess,
            new QuotaPlacementService(context), new ExternalFolderService(context));
    }

    /// <summary>
    /// Seeds basic entities: provider (GoogleDrive), tenant, department, user, quota allocation.
    /// </summary>
    public static (StorageProvider provider, Tenant tenant, Department dept, User user, QuotaAllocation alloc)
        Seed(AppDbContext ctx, long allocGranted = 1_000_000, long allocUsed = 0,
            StorageProviderType providerType = StorageProviderType.GoogleDrive)
    {
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = providerType.ToString() + "-" + Guid.NewGuid().ToString("N")[..4],
            Type = providerType,
            TotalCapacityBytes = 10_000_000,
            IsActive = true,
            ConfigEncrypted = string.Empty
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "Test Org", Code = "TST" + Guid.NewGuid().ToString("N")[..3],
            StorageQuotaBytes = 10_000_000
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT" + Guid.NewGuid().ToString("N")[..3],
            QuotaBytes = 5_000_000, IsActive = true
        };
        var user = new User(tenant.Id, dept.Id, $"u-{Guid.NewGuid():N}@test.example", "An", "Nguyen", null);
        var role = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider.Id,
            RootAllocationId = allocId,
            GrantedBytes = allocGranted, UsedBytes = allocUsed
        };
        var userQuota = new UserStorageQuota
        {
            UserId = user.Id, QuotaBytes = allocGranted, UsedBytes = allocUsed
        };
        ctx.StorageProviders.Add(provider);
        ctx.Tenants.Add(tenant);
        ctx.Departments.Add(dept);
        ctx.Users.Add(user);
        ctx.Roles.Add(role);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id });
        ctx.QuotaAllocations.Add(alloc);
        ctx.UserStorageQuotas.Add(userQuota);
        ctx.ExternalFolders.Add(new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = user.Id,
            ExternalFolderId = "ext-folder-root"
        });
        return (provider, tenant, dept, user, alloc);
    }

    public void SetupCurrentUser(User user, Tenant tenant, Department dept)
    {
        CurrentUserMock.Setup(x => x.UserId).Returns(user.Id);
        CurrentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        CurrentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);
        CurrentUserMock.Setup(x => x.Role).Returns("Employee");
    }

    /// <summary>
    /// Creates a mock storage that also sets up GetProgressAsync and ResolveCompletedAsync.
    /// </summary>
    public Mock<IStorageService> SetupStorage(
        long resolvedSizeBytes = 100,
        string contentType = "application/octet-stream",
        string resolvedObjectKey = "real-file",
        string? providerHash = null,
        IReadOnlyList<MultipartPart>? progressParts = null)
    {
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IRangeObjectStorage>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("upload-id-" + Guid.NewGuid().ToString("N")[..8]);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.InspectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartObjectInfo(resolvedSizeBytes, contentType));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.AbortAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IReadOnlyList<MultipartPart>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.PresignPartAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
                It.IsAny<TimeSpan>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Uri("https://s3.example.test/presigned"));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.GetProgressAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadProgress(resolvedSizeBytes, progressParts ?? Array.Empty<MultipartPart>(), true));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.ResolveCompletedAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResolvedObject(resolvedObjectKey, resolvedSizeBytes, contentType, providerHash));
        StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);
        return storageMock;
    }

    public void Dispose() { }
}
