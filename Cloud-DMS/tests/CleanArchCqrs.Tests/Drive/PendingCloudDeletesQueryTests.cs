using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetPendingCloudDeletes;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Drive;

/// <summary>
/// Hai tep ket o Lifecycle=Purging suot 29 tieng, outbox Failed 24 lan, va khong mot man hinh nao
/// cho thay dieu do — nguyen nhan that chi doc duoc trong log cua worker. Man hinh nay la cho
/// nguoi van hanh thay chinh xac tep nao chua xoa duoc tren cloud va provider bao loi gi.
/// </summary>
public sealed class PendingCloudDeletesQueryTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Provider = Guid.NewGuid();

    private static AppDbContext Seed(out FileEntry purging)
    {
        var db = TestDbContextFactory.Create();
        db.StorageProviders.Add(new StorageProvider
        {
            Id = Provider, Name = "Storage 2", Type = StorageProviderType.GoogleDrive,
            AccountEmail = "kho@gmail.com"
        });
        purging = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = Tenant, OwnerId = Guid.NewGuid(),
            Name = "ket-tren-cloud.pdf", StorageKey = "drive-key-1", ContentType = "application/pdf",
            SizeBytes = 5650, DriveKind = DriveKind.Personal, DriveOwnerId = Guid.NewGuid(),
            Lifecycle = FileLifecycle.Purging, IsDeleted = true,
            DeletedAt = DateTime.UtcNow.AddHours(-29), StorageProviderId = Provider
        };
        var active = new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = Tenant, OwnerId = Guid.NewGuid(),
            Name = "binh-thuong.pdf", StorageKey = "drive-key-2", ContentType = "application/pdf",
            SizeBytes = 100, DriveKind = DriveKind.Personal, DriveOwnerId = Guid.NewGuid(),
            Lifecycle = FileLifecycle.Active, StorageProviderId = Provider
        };
        db.FileEntries.AddRange(purging, active);
        db.SaveChanges();
        return db;
    }

    private static DocumentOutboxMessage Message(Guid fileId, string? failure, int attempts, DateTimeOffset next)
        => new()
        {
            Id = Guid.NewGuid(), TenantId = Tenant, FileId = fileId, DocumentVersion = 1,
            EventType = "DocumentReconcile", Status = DocumentOutboxStatus.Failed,
            FailureCode = failure, AttemptCount = attempts,
            NextAttemptAt = next, CreatedAt = next.UtcDateTime
        };

    private static GetPendingCloudDeletesQueryHandler Handler(AppDbContext db) => new(db);

    [Fact]
    public async Task ChiTraVeTepDangKetOPurging()
    {
        using var db = Seed(out var purging);

        var rows = await Handler(db).Handle(new GetPendingCloudDeletesQuery(), default);

        var row = Assert.Single(rows);
        Assert.Equal(purging.Id, row.FileId);
        Assert.Equal("ket-tren-cloud.pdf", row.FileName);
        Assert.Equal(5650, row.SizeBytes);
    }

    [Fact]
    public async Task KemTenProviderVaEmailTaiKhoan()
    {
        using var db = Seed(out _);

        var row = Assert.Single(await Handler(db).Handle(new GetPendingCloudDeletesQuery(), default));

        Assert.Equal("Storage 2", row.ProviderName);
        Assert.Equal("kho@gmail.com", row.ProviderAccountEmail);
    }

    [Fact]
    public async Task LayFailureCodeCuaLanThuGanNhat()
    {
        using var db = Seed(out var purging);
        db.DocumentOutboxMessages.AddRange(
            Message(purging.Id, "INDEX_DEPENDENCY_OR_PROCESSING_FAILURE", 8, DateTimeOffset.UtcNow.AddHours(-5)),
            Message(purging.Id, "STORAGE_CREDENTIAL_INVALID", 8, DateTimeOffset.UtcNow.AddMinutes(-10)));
        await db.SaveChangesAsync();

        var row = Assert.Single(await Handler(db).Handle(new GetPendingCloudDeletesQuery(), default));

        Assert.Equal("STORAGE_CREDENTIAL_INVALID", row.FailureCode);
        Assert.Equal(8, row.AttemptCount);
    }

    [Fact]
    public async Task ChuaCoLanThuNao_ThiFailureCodeLaNull()
    {
        using var db = Seed(out _);

        var row = Assert.Single(await Handler(db).Handle(new GetPendingCloudDeletesQuery(), default));

        Assert.Null(row.FailureCode);
    }

    [Fact]
    public async Task KhongCoTepKet_ThiTraVeRong()
    {
        using var db = TestDbContextFactory.Create();

        Assert.Empty(await Handler(db).Handle(new GetPendingCloudDeletesQuery(), default));
    }
}
