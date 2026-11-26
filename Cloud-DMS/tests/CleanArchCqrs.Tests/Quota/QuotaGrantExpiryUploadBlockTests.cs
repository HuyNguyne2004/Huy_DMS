using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// T-26 (chá»‰ viáº¿t test, khÃ´ng code nghiá»‡p vá»¥ má»›i): sau khi QuotaGrantExpiryWorker (T-24) trá»« quota vá» má»©c
/// cÅ© (lÃ m UsedBytes vÆ°á»£t QuotaBytes má»›i), UploadFileCommandHandler Ä‘Ã£ cÃ³ sáºµn check
/// "UsedBytes + FileSize <= QuotaBytes" (BÆ¯á»šC 1 trong handler) pháº£i cháº·n upload file Má»šI, tráº£ lá»—i rÃµ rÃ ng,
/// vÃ  KHÃ”NG xoÃ¡/Ä‘á»¥ng tá»›i dá»¯ liá»‡u Ä‘Ã£ cÃ³ (Q-7 â€” chá»‰ cháº·n táº¡o má»›i, giá»¯ nguyÃªn file cÅ©/UsedBytes).
/// MÃ´ phá»ng tráº¡ng thÃ¡i "sau khi worker trá»« quota" trá»±c tiáº¿p trÃªn dá»¯ liá»‡u (khÃ´ng cáº§n cháº¡y worker tháº­t á»Ÿ
/// Ä‘Ã¢y â€” worker dÃ¹ng ExecuteUpdateAsync, chá»‰ cháº¡y Ä‘Æ°á»£c trÃªn MySQL tháº­t, xem
/// QuotaGrantExpiryWorkerIntegrationTests cho T-24/T-25 vá»›i dá»¯ liá»‡u MySQL tháº­t).
/// </summary>
public class QuotaGrantExpiryUploadBlockTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IStorageServiceFactory> _storageFactoryMock = new();
    private readonly Mock<IVirusScannerService> _virusScannerMock = new();
    private readonly Mock<ILogger<UploadFileCommandHandler>> _loggerMock = new();

    [Fact]
    public async Task UploadAfterGrantExpiry_UsedBytesExceedsNewQuota_BlocksNewUpload_KeepsExistingDataIntact()
    {
        // Arrange: Employee Ä‘Ã£ Ä‘Æ°á»£c duyá»‡t táº¡m thá»i +3GB (tá»•ng quota 4GB), Ä‘Ã£ dÃ¹ng háº¿t ~3.5GB (tá»‡p cÅ©).
        // Grant háº¿t háº¡n, worker (T-24) Ä‘Ã£ trá»« quota vá» láº¡i 1GB -> UsedBytes (3.5GB) > QuotaBytes (1GB) má»›i.
        using var context = TestDbContextFactory.Create();
        const long GB = 1024L * 1024 * 1024;
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Acme Corp", Code = "ACME", StorageQuotaBytes = 100 * GB };
        var provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Local", Type = StorageProviderType.Local, TotalCapacityBytes = 1000 * GB };

        var department = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT", StorageQuotaBytes = 50 * GB, IsActive = true };
        var employee = new User(tenant.Id, department.Id, "emp@acme.com", "John", "Doe", null);
        var employeeRole = new Role { Id = Guid.NewGuid(), Name = "Employee" };

        // Sau khi worker thu há»“i grant: QuotaBytes Ä‘Ã£ vá» láº¡i má»©c cÅ© (1GB), nhÆ°ng UsedBytes váº«n cÃ²n 3.5GB
        // (file Ä‘Ã£ táº£i trong lÃºc quota táº¡m thá»i cÃ²n hiá»‡u lá»±c - KHÃ”NG bá»‹ xoÃ¡, Ä‘Ãºng Q-7).
        var existingUsedBytes = (long)(3.5 * GB);
        var userQuota = new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = employee.Id,
            DepartmentId = department.Id,
            QuotaBytes = 1 * GB,
            UsedBytes = existingUsedBytes
        };

        context.StorageProviders.Add(provider);
        context.Tenants.Add(tenant);
        context.Departments.Add(department);
        context.Users.Add(employee);
        context.Roles.Add(employeeRole);
        context.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });
        context.UserStorageQuotas.Add(userQuota);
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(employee.Id);
        _currentUserServiceMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserServiceMock.Setup(x => x.Role).Returns("Employee");

        var security = new FileReadFixture(context, _currentUserServiceMock);
        var handler = new UploadFileCommandHandler(
            context,
            _storageFactoryMock.Object,
            _virusScannerMock.Object,
            _currentUserServiceMock.Object,
            _loggerMock.Object,
            new UploadAuthorization(context, security.Resolver, security.Snapshots, new FileAclQuery(context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object), security.Access, new AccessPolicyEvaluator(),
                new DriveAccessService(_currentUserServiceMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object)),
            new UploadQuota(context),
            new Mock<IAuthorizationMutationCoordinator>(MockBehavior.Strict).Object,
            new DriveAccessService(_currentUserServiceMock.Object, context, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object),
            new QuotaPlacementService(context),
            new ExternalFolderService(context),
            new Mock<IHandoverLockGuard>().Object);

        // Thá»­ táº£i thÃªm 1 file má»›i (10 byte) - dÃ¹ nhá», váº«n vÆ°á»£t vÃ¬ Ä‘Ã£ Ã¢m so vá»›i quota má»›i.
        using var stream = new MemoryStream(new byte[10]);
        var command = new UploadFileCommand
        {
            FileName = "new-file.pdf",
            ContentType = "application/pdf",
            FileSize = 10,
            FileStream = stream
        };

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert: bá»‹ cháº·n, cÃ³ lá»—i rÃµ rÃ ng.
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Đã vượt hạn mức lưu trữ");

        // Assert: KHÃ”NG xoÃ¡/Ä‘á»¥ng dá»¯ liá»‡u nÃ o Ä‘Ã£ cÃ³ - UsedBytes giá»¯ nguyÃªn, QuotaBytes giá»¯ nguyÃªn,
        // khÃ´ng cÃ³ FileEntry má»›i Ä‘Æ°á»£c táº¡o (Q-7: chá»‰ cháº·n táº¡o má»›i, giá»¯ nguyÃªn file cÅ©).
        var reloadedQuota = await context.UserStorageQuotas.AsNoTracking().SingleAsync(q => q.UserId == employee.Id);
        reloadedQuota.UsedBytes.Should().Be(existingUsedBytes);
        reloadedQuota.QuotaBytes.Should().Be(1 * GB);
        (await context.FileEntries.CountAsync()).Should().Be(0);
    }
}

