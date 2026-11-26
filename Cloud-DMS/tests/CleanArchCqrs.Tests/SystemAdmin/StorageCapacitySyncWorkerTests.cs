using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Workers;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

public class StorageCapacitySyncWorkerTests
{
    private static StorageProvider MakeProvider(string name, bool isActive = true,
        long totalBytes = 100L * 1024 * 1024 * 1024,
        long usedBytes = 20L * 1024 * 1024 * 1024,
        long externalUsed = 0) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            TotalCapacityBytes = totalBytes,
            UsedCapacityBytes = usedBytes,
            ExternalUsedBytes = externalUsed,
            IsActive = isActive
        };

    private static (StorageCapacitySyncWorker worker, Mock<IStorageServiceFactory> factoryMock, Mock<IStorageProviderAlertMonitor> monitorMock)
        CreateWorker(Infrastructure.Persistence.AppDbContext db)
    {
        var factoryMock = new Mock<IStorageServiceFactory>();
        var monitorMock = new Mock<IStorageProviderAlertMonitor>();

        var scopeFactory = new Mock<IServiceScopeFactory>();
        var scope = new Mock<IServiceScope>();
        var provider = new Mock<IServiceProvider>();

        provider.Setup(p => p.GetService(typeof(Infrastructure.Persistence.AppDbContext))).Returns(db);
        provider.Setup(p => p.GetService(typeof(IStorageServiceFactory))).Returns(factoryMock.Object);
        provider.Setup(p => p.GetService(typeof(IStorageProviderAlertMonitor))).Returns(monitorMock.Object);

        scope.Setup(s => s.ServiceProvider).Returns(provider.Object);
        scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

        var worker = new StorageCapacitySyncWorker(scopeFactory.Object, NullLogger<StorageCapacitySyncWorker>.Instance);
        return (worker, factoryMock, monitorMock);
    }

    [Fact]
    public async Task Worker_UpdatesExternalFromReported_AndLastSync()
    {
        // reported used 30GB, system 20GB → External 10GB.
        using var db = TestDbContextFactory.Create();
        var gb = 1024L * 1024 * 1024;
        var provider = MakeProvider("P1", usedBytes: 20 * gb);
        db.StorageProviders.Add(provider);
        await db.SaveChangesAsync();

        var (worker, factoryMock, monitorMock) = CreateWorker(db);

        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.GetProviderQuotaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageQuotaDto(100 * gb, 30 * gb, 70 * gb)); // reported used = 30GB

        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == provider.Id)))
            .Returns(storageMock.Object);

        var count = await worker.ProcessAsync(CancellationToken.None);

        count.Should().Be(1);

        var updated = await db.StorageProviders.FirstAsync(p => p.Id == provider.Id);
        updated.TotalCapacityBytes.Should().Be(100 * gb);
        updated.ExternalUsedBytes.Should().Be(10 * gb); // 30GB reported - 20GB system = 10GB external
        updated.LastSyncAt.Should().NotBeNull();

        monitorMock.Verify(m => m.ReevaluateAsync(provider.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Worker_OneProviderThrows_OthersStillUpdated()
    {
        using var db = TestDbContextFactory.Create();
        var gb = 1024L * 1024 * 1024;
        var p1 = MakeProvider("P1");
        var p2 = MakeProvider("P2");
        db.StorageProviders.AddRange(p1, p2);
        await db.SaveChangesAsync();

        var (worker, factoryMock, monitorMock) = CreateWorker(db);

        // P1 throws
        var storage1 = new Mock<IStorageService>();
        storage1.Setup(s => s.GetProviderQuotaAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("connection error"));
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == p1.Id)))
            .Returns(storage1.Object);

        // P2 succeeds
        var storage2 = new Mock<IStorageService>();
        storage2.Setup(s => s.GetProviderQuotaAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageQuotaDto(100 * gb, 5 * gb, 95 * gb));
        factoryMock.Setup(f => f.CreateService(It.Is<StorageProvider>(p => p.Id == p2.Id)))
            .Returns(storage2.Object);

        var count = await worker.ProcessAsync(CancellationToken.None);

        count.Should().Be(1); // chỉ P2 thành công

        var updated2 = await db.StorageProviders.FirstAsync(p => p.Id == p2.Id);
        updated2.LastSyncAt.Should().NotBeNull();

        // P2 gọi ReevaluateAsync, P1 không
        monitorMock.Verify(m => m.ReevaluateAsync(p2.Id, It.IsAny<CancellationToken>()), Times.Once);
        monitorMock.Verify(m => m.ReevaluateAsync(p1.Id, It.IsAny<CancellationToken>()), Times.Never);
    }
}
