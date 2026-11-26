using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Hubs;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Background worker giám sát vòng đời tệp tin:
/// 1. Gửi cảnh báo trước 7 ngày cho Người tải lên (Uploader / Owner) và TenantAdmin.
/// 2. Tự động xóa vĩnh viễn (Permanent Purge) tệp tin khi chạm mốc hết hạn (ExpiresAt <= nowUtc).
/// </summary>
public sealed class FileRetentionMonitoringWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _configuration;
    private readonly ILogger<FileRetentionMonitoringWorker> _logger;

    public FileRetentionMonitoringWorker(
        IServiceScopeFactory scopes,
        IConfiguration configuration,
        ILogger<FileRetentionMonitoringWorker> logger)
    {
        _scopes = scopes;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalMinutes = _configuration.GetValue<int?>("RetentionSettings:CheckIntervalMinutes") ?? 60;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, intervalMinutes)));
        do
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                await ProcessRetentionMonitoringAsync(now, stoppingToken);
                await ProcessExpiredFilesPurgeAsync(now, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi xảy ra trong quá trình quét vòng đời thời hạn lưu trữ tệp tin.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Xử lý quét các tệp tin sắp hết hạn và gửi cảnh báo kép. Public để phục vụ kiểm thử đơn vị.
    /// </summary>
    public async Task<int> ProcessRetentionMonitoringAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var migrationLease = await CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (migrationLease is null) return 0;
        ct = CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.Cancellation(migrationLease, ct);

        var warningDays = _configuration.GetValue<int?>("RetentionSettings:WarningDaysBeforeExpiry") ?? 7;
        var threshold = nowUtc.AddDays(warningDays);

        var filesToWarn = await db.FileEntries
            .Where(f => f.Lifecycle == FileLifecycle.Active
                     && !f.IsDeleted
                     && f.ExpiresAt.HasValue
                     && f.ExpiresAt.Value <= threshold
                     && f.ExpiresAt.Value > nowUtc
                     && f.ExpiryWarningSentAt == null)
            .OrderBy(f => f.ExpiresAt)
            .Take(500)
            .Select(f => new
            {
                f.Id,
                f.TenantId,
                f.OwnerId,
                f.Name,
                f.SizeBytes,
                ExpiresAt = f.ExpiresAt!.Value
            })
            .ToListAsync(ct);

        if (filesToWarn.Count == 0)
        {
            return 0;
        }

        var notifications = new List<Notification>();

        // 1. Kênh 1: Thông báo cho Người tải lên sở hữu tệp (Uploader / Owner)
        var userGroups = filesToWarn.GroupBy(f => f.OwnerId);
        foreach (var ug in userGroups)
        {
            var fileCount = ug.Count();
            string title = "Cảnh báo: Tệp tin sắp hết hạn lưu trữ";
            string content = fileCount == 1
                ? $"Tệp tin '{ug.First().Name}' của bạn sẽ hết hạn lưu trữ vào ngày {ug.First().ExpiresAt:dd/MM/yyyy}. Vui lòng tải về sao lưu máy cá nhân hoặc gia hạn nếu cần giữ lại."
                : $"Bạn có {fileCount} tệp tin sắp hết hạn lưu trữ trong {warningDays} ngày tới. Vui lòng kiểm tra danh sách tệp sắp hết hạn để tải về sao lưu hoặc gia hạn.";

            notifications.Add(new Notification
            {
                Id = Guid.NewGuid(),
                RecipientUserId = ug.Key,
                Channel = NotificationChannel.InApp,
                Title = title,
                Content = content,
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            });
        }

        // 2. Kênh 2: Thông báo tổng hợp Quota cho Quản trị viên tổ chức (TenantAdmin)
        var tenantGroups = filesToWarn.GroupBy(f => f.TenantId);
        foreach (var tg in tenantGroups)
        {
            var tenantId = tg.Key;
            var count = tg.Count();
            var totalBytes = tg.Sum(f => f.SizeBytes);
            var formattedBytes = FormatBytes(totalBytes);

            var adminUserIds = await db.UserRoles
                .Where(ur => ur.Role.Name == "TenantAdmin" && ur.User.TenantId == tenantId && ur.User.IsActive)
                .Select(ur => ur.UserId)
                .Distinct()
                .ToListAsync(ct);

            foreach (var adminId in adminUserIds)
            {
                notifications.Add(new Notification
                {
                    Id = Guid.NewGuid(),
                    RecipientUserId = adminId,
                    Channel = NotificationChannel.InApp,
                    Title = "Báo cáo tệp tin sắp hết hạn lưu trữ",
                    Content = $"Tổ chức của bạn có {count} tệp tin với tổng dung lượng {formattedBytes} sắp hết hạn lưu trữ trong {warningDays} ngày tới. Bạn có thể kiểm tra và giải phóng dung lượng trong mục Quản trị lưu trữ.",
                    IsRead = false,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        if (notifications.Count > 0)
        {
            db.Notifications.AddRange(notifications);
            await db.SaveChangesAsync(ct);

            // Bắn SignalR realtime cho người dùng đang online (Best-effort)
            var hubContext = scope.ServiceProvider.GetService<IHubContext<NotificationHub>>();
            if (hubContext != null)
            {
                foreach (var notif in notifications)
                {
                    try
                    {
                        await hubContext.Clients.User(notif.RecipientUserId.ToString())
                            .SendAsync("ReceiveNotification", new
                            {
                                id = notif.Id,
                                title = notif.Title,
                                content = notif.Content,
                                type = notif.Type.ToString(),
                                createdAt = notif.CreatedAt
                            }, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[SignalR] Lỗi gửi cảnh báo sắp hết hạn tới user {UserId}", notif.RecipientUserId);
                    }
                }
            }

            // Gửi email cảnh báo qua Gmail cho Người sở hữu tệp (Owner) (Best-effort)
            var emailService = scope.ServiceProvider.GetService<IEmailService>();
            if (emailService != null)
            {
                foreach (var ug in userGroups)
                {
                    try
                    {
                        var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == ug.Key && u.IsActive, ct);
                        if (owner != null && !string.IsNullOrWhiteSpace(owner.Email))
                        {
                            var sampleFile = ug.First();
                            var remainingDays = (int)Math.Max(1, Math.Ceiling((sampleFile.ExpiresAt - nowUtc).TotalDays));
                            await emailService.SendExpiringFilesWarningAsync(
                                owner.Email,
                                owner.FullName,
                                sampleFile.Name,
                                sampleFile.ExpiresAt,
                                remainingDays,
                                ct);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[Gmail] Lỗi gửi email cảnh báo tệp sắp hết hạn tới user {UserId}", ug.Key);
                    }
                }
            }
        }

        // 3. Atomic Batch Update: Đánh dấu ExpiryWarningSentAt chống spam lặp lại
        var warnedIds = filesToWarn.Select(f => f.Id).ToList();
        await db.FileEntries
            .Where(f => warnedIds.Contains(f.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.ExpiryWarningSentAt, nowUtc), ct);

        _logger.LogInformation("FileRetentionMonitoringWorker đã xử lý cảnh báo hết hạn cho {Count} tệp tin.", filesToWarn.Count);
        return filesToWarn.Count;
    }

    /// <summary>
    /// Tự động xóa vĩnh viễn (Hard Purge) các tệp tin đã chạm mốc hết hạn lưu trữ (ExpiresAt <= nowUtc).
    /// </summary>
    public async Task<int> ProcessExpiredFilesPurgeAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storageFactory = scope.ServiceProvider.GetService<IStorageServiceFactory>();
        var quotaReleaseWriter = scope.ServiceProvider.GetService<IQuotaReleaseWriter>();

        var expiredFiles = await db.FileEntries
            .Include(f => f.Metadata)
            .Where(f => f.Lifecycle == FileLifecycle.Active
                     && !f.IsDeleted
                     && f.ExpiresAt.HasValue
                     && f.ExpiresAt.Value <= nowUtc)
            .OrderBy(f => f.ExpiresAt)
            .Take(500)
            .ToListAsync(ct);

        if (expiredFiles.Count == 0)
        {
            return 0;
        }

        var notifications = new List<Notification>();

        foreach (var file in expiredFiles)
        {
            // 1. Tiêu hủy tệp vật lý trên Cloud Storage
            if (!string.IsNullOrWhiteSpace(file.StorageKey) && storageFactory != null)
            {
                var provider = await db.StorageProviders
                    .FirstOrDefaultAsync(p => p.Id == file.StorageProviderId && p.IsActive, ct)
                    ?? await db.StorageProviders.FirstOrDefaultAsync(p => p.IsActive, ct);

                if (provider != null)
                {
                    try
                    {
                        var storageService = storageFactory.CreateService(provider);
                        await storageService.DeleteFileAsync(file.StorageKey, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Lỗi mạng khi xóa tệp vật lý {StorageKey} trên Cloud Storage lúc tệp hết hạn. Ghi Outbox để dọn bù.", file.StorageKey);
                        db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                        {
                            Id = Guid.NewGuid(),
                            TenantId = file.TenantId,
                            FileId = file.Id,
                            DocumentVersion = file.DocumentVersion,
                            EventType = "FileExpiredStorageCleanup",
                            IdempotencyKey = $"FileExpiredStorageCleanup-{file.Id}-{Guid.NewGuid():N}",
                            Payload = file.StorageKey,
                            CreatedAt = DateTime.UtcNow
                        });
                    }
                }
            }

            // 2. Trả lại dung lượng Quota cho tổ chức / người dùng
            if (!file.QuotaReleasedAt.HasValue && quotaReleaseWriter != null)
            {
                try
                {
                    await quotaReleaseWriter.ReleaseAsync(file, ct);
                    file.QuotaReleasedAt = DateTimeOffset.UtcNow;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Lỗi giải phóng Quota khi tệp {FileId} hết hạn lưu trữ.", file.Id);
                }
            }

            // 3. Tạo thông báo In-App cho Chủ sở hữu tệp (Uploader / Owner)
            notifications.Add(new Notification
            {
                Id = Guid.NewGuid(),
                RecipientUserId = file.OwnerId,
                Channel = NotificationChannel.InApp,
                Title = "Tệp tin đã hết hạn lưu trữ",
                Content = $"Tệp tin '{file.Name}' của bạn đã hết hạn lưu trữ vào ngày {file.ExpiresAt:dd/MM/yyyy} và đã được hệ thống xóa vĩnh viễn để giải phóng dung lượng Quota.",
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            });

            // 4. Ghi AuditLog
            db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = file.TenantId,
                UserId = file.OwnerId,
                Action = "FileExpiredAutoPurged",
                EntityName = "FileEntry",
                Details = $"Hệ thống tự động xóa vĩnh viễn tệp '{file.Name}' do chạm mốc hết hạn lưu trữ ({file.ExpiresAt:dd/MM/yyyy HH:mm:ss} UTC).",
                CreatedAt = DateTime.UtcNow
            });

            // 5. Cập nhật trạng thái vòng đời tệp (Soft Delete & Purge Transition theo Clean Architecture)
            file.Lifecycle = FileLifecycle.Purging;
            file.IsDeleted = true;
            file.DeletedAt = DateTime.UtcNow;
        }

        if (notifications.Count > 0)
        {
            db.Notifications.AddRange(notifications);
        }

        await db.SaveChangesAsync(ct);

        // Bắn SignalR realtime cho Người sở hữu tệp (Best-effort)
        var hubContext = scope.ServiceProvider.GetService<IHubContext<NotificationHub>>();
        if (hubContext != null && notifications.Count > 0)
        {
            foreach (var notif in notifications)
            {
                try
                {
                    await hubContext.Clients.User(notif.RecipientUserId.ToString())
                        .SendAsync("ReceiveNotification", new
                        {
                            id = notif.Id,
                            title = notif.Title,
                            content = notif.Content,
                            type = notif.Type.ToString(),
                            createdAt = notif.CreatedAt
                        }, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[SignalR] Lỗi gửi thông báo tệp đã xóa vĩnh viễn tới user {UserId}", notif.RecipientUserId);
                }
            }
        }

        // Gửi email thông báo tiêu hủy qua Gmail cho Người sở hữu tệp (Owner) (Best-effort)
        var emailService = scope.ServiceProvider.GetService<IEmailService>();
        if (emailService != null)
        {
            var filesByOwner = expiredFiles.GroupBy(f => f.OwnerId);
            foreach (var og in filesByOwner)
            {
                try
                {
                    var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == og.Key && u.IsActive, ct);
                    if (owner != null && !string.IsNullOrWhiteSpace(owner.Email))
                    {
                        foreach (var f in og)
                        {
                            await emailService.SendFileExpiredPurgedNotificationAsync(
                                owner.Email,
                                owner.FullName,
                                f.Name,
                                f.ExpiresAt!.Value,
                                ct);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[Gmail] Lỗi gửi email thông báo tệp đã hết hạn tới user {UserId}", og.Key);
                }
            }
        }

        _logger.LogInformation("FileRetentionMonitoringWorker đã tự động xóa vĩnh viễn {Count} tệp tin hết hạn.", expiredFiles.Count);
        return expiredFiles.Count;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        double len = bytes;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len /= 1024;
        }
        return $"{len:0.##} {sizes[order]}";
    }
}
