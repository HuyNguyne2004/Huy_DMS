using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

public class DirectCloudUploadTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IStorageServiceFactory> _storageFactoryMock = new();
    private readonly Mock<IAuthorizationMutationCoordinator> _coordinatorMock = new();
    private readonly IConfiguration _configuration;

    public DirectCloudUploadTests()
    {
        _configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
    }

    [Fact]
    public void MultipartUploadSessionDto_DefaultsToS3AndStandardChunkSize()
    {
        var sessionId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var expiresAt = DateTimeOffset.UtcNow.AddHours(1);

        var dto = new MultipartUploadSessionDto(sessionId, fileId, 1, expiresAt, 1024);

        dto.Protocol.Should().Be("S3Multipart");
        dto.DirectUploadUrl.Should().BeNull();
        dto.RecommendedChunkSizeBytes.Should().Be(3276800);
    }

    [Fact]
    public void MultipartUploadSessionDto_SupportsDirectResumableUri()
    {
        var sessionId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var expiresAt = DateTimeOffset.UtcNow.AddHours(1);
        var directUrl = "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&upload_id=xyz";

        var dto = new MultipartUploadSessionDto(sessionId, fileId, 1, expiresAt, 5000, "ResumableUri", directUrl, 3276800);

        dto.Protocol.Should().Be("ResumableUri");
        dto.DirectUploadUrl.Should().Be(directUrl);
        dto.RecommendedChunkSizeBytes.Should().Be(3276800);
    }

    [Fact]
    public void CompleteMultipartUploadCommand_SupportsExternalCloudFileId()
    {
        var sessionId = Guid.NewGuid();
        var cloudFileId = "01ABCD123456789";

        var command = new CompleteMultipartUploadCommand(sessionId, null, cloudFileId);

        command.SessionId.Should().Be(sessionId);
        command.Parts.Should().BeNull();
        command.ExternalCloudFileId.Should().Be(cloudFileId);
    }

    [Fact]
    public async Task BeginAsync_WhenProviderIsLocal_ThrowsNotSupportedException()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme Corp", Code = "ACME" };
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "Local Storage",
            Type = StorageProviderType.Local,
            TotalCapacityBytes = 10000000,
            IsActive = true
        };
        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Engineering",
            Code = "ENG",
            StorageQuotaBytes = 5000000,
            IsActive = true
        };
        var user = new User(tenant.Id, department.Id, "dev@acme.com", "Alice", "Smith", null);
        var role = new Role { Id = Guid.NewGuid(), Name = "Employee" };

        // QuotaAllocation so PickAsync succeeds before the Local check
        var allocationId = Guid.NewGuid();
        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(department);
        context.Users.Add(user);
        context.Roles.Add(role);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id });
        context.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = allocationId, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider.Id, RootAllocationId = allocationId,
            GrantedBytes = 100000, UsedBytes = 0
        });
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(user.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var driveAccess = new DriveAccessService(_currentUserServiceMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var uploadAuth = new UploadAuthorization(context, security.Resolver, security.Snapshots,
            new FileAclQuery(context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object), security.Access, new AccessPolicyEvaluator(), driveAccess);
        var quota = new UploadQuota(context);

        var service = new MultipartUploadService(context, uploadAuth, quota, _storageFactoryMock.Object,
            _coordinatorMock.Object, _configuration, driveAccess,
            new QuotaPlacementService(context), new ExternalFolderService(context),
            new Mock<IHandoverLockGuard>().Object);

        var command = new BeginMultipartUploadCommand("test_report.pdf", 5000, null, null, Guid.NewGuid().ToString("N"), ArchiveKind: "file");

        // Act & Assert
        var act = () => service.BeginAsync(command, CancellationToken.None);
        await act.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*Local storage does not support direct cloud uploads.*");
    }

    [Fact]
    public async Task CompleteAsync_WhenNeitherPartsNorExternalCloudFileIdProvided_ThrowsArgumentException()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "Google Drive",
            Type = StorageProviderType.GoogleDrive,
            TotalCapacityBytes = 10000000,
            IsActive = true
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = "Acme Corp",
            Code = "ACME",
            StorageQuotaBytes = 10000000
        };
        var user = new User(tenant.Id, null, "dev@acme.com", "Alice", "Smith", null);
        var session = new FileUploadSession
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = user.Id,
            QuotaUserId = user.Id,
            FileId = Guid.NewGuid(),
            DocumentVersion = 1,
            ProviderId = provider.Id,
            ObjectKey = "dummy-key",
            MultipartUploadId = "https://upload.dummy",
            FileName = "test.pdf",
            ReservedBytes = 1000,
            IdempotencyKey = "key1",
            RequestHash = "hash1",
            Status = FileUploadStatus.Pending,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        };

        context.Tenants.Add(tenant);
        context.Users.Add(user);
        context.StorageProviders.Add(provider);
        context.FileUploadSessions.Add(session);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(user.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var driveAccess = new DriveAccessService(_currentUserServiceMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var uploadAuth = new UploadAuthorization(context, security.Resolver, security.Snapshots,
            new FileAclQuery(context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object), security.Access, new AccessPolicyEvaluator(), driveAccess);
        var quota = new UploadQuota(context);

        var service = new MultipartUploadService(context, uploadAuth, quota, _storageFactoryMock.Object,
            _coordinatorMock.Object, _configuration, driveAccess,
            new QuotaPlacementService(context), new ExternalFolderService(context),
            new Mock<IHandoverLockGuard>().Object);

        var command = new CompleteMultipartUploadCommand(session.Id, null, null);

        // Act & Assert
        var act = () => service.CompleteAsync(command, CancellationToken.None);
        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*Either parts list (for S3) or external cloud file ID (for Google/OneDrive) must be provided.*");
    }
}
