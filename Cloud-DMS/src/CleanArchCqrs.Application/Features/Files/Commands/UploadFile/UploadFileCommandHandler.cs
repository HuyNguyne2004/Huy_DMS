using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Files.Commands.UploadFile;

public class UploadFileCommandHandler : IRequestHandler<UploadFileCommand, Result<FileEntryDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IVirusScannerService _virusScannerService;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<UploadFileCommandHandler> _logger;
    private readonly UploadAuthorization _authorization;
    private readonly UploadQuota _quota;
    private readonly IAuthorizationMutationCoordinator _coordinator;
    private readonly IDriveAccessService _driveAccess;
    private readonly IQuotaPlacementService _quotaPlacement;
    private readonly IExternalFolderService _externalFolderService;
    private readonly IHandoverLockGuard _lockGuard;

    public UploadFileCommandHandler(
        IApplicationDbContext context,
        IStorageServiceFactory storageServiceFactory,
        IVirusScannerService virusScannerService,
        ICurrentUserService currentUserService,
        ILogger<UploadFileCommandHandler> logger,
        UploadAuthorization authorization,
        UploadQuota quota,
        IAuthorizationMutationCoordinator coordinator,
        IDriveAccessService driveAccess,
        IQuotaPlacementService quotaPlacement,
        IExternalFolderService externalFolderService,
        IHandoverLockGuard? lockGuard = null)
    {
        _context = context;
        _storageServiceFactory = storageServiceFactory;
        _virusScannerService = virusScannerService;
        _currentUserService = currentUserService;
        _logger = logger;
        _authorization = authorization;
        _quota = quota;
        _coordinator = coordinator;
        _driveAccess = driveAccess;
        _quotaPlacement = quotaPlacement;
        _externalFolderService = externalFolderService;
        _lockGuard = lockGuard;
    }

    public async Task<Result<FileEntryDto>> Handle(UploadFileCommand request, CancellationToken cancellationToken)
    {
        var (uploadContext, authorizedUser, scopeStamps) = await _authorization.RequireAsync(
            request.FolderId, null, cancellationToken);
        if (request.FileSize <= 0 || request.FileName.Length > 255)
            return Result<FileEntryDto>.Failure("Kích thước hoặc tên tệp không hợp lệ.");
        if (!request.FileStream.CanSeek || request.FileStream.Length != request.FileSize)
            return Result<FileEntryDto>.Failure("Luồng tệp không hỗ trợ xác minh kích thước.");
        Guid? currentUserId = _currentUserService.UserId;
        if (!currentUserId.HasValue)
        {
            return Result<FileEntryDto>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng.");
        }

        Guid? currentTenantId = _currentUserService.TenantId;

        // BẢO MẬT: Chống giả mạo UserId
        if (request.UserIdOverride.HasValue && request.UserIdOverride != currentUserId)
        {
            _logger.LogWarning("Security Alert: User {UserId} attempted unauthorized UserIdOverride to {OverrideId}", currentUserId, request.UserIdOverride);
            _context.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = currentTenantId ?? Guid.Empty,
                UserId = currentUserId.Value,
                Action = "SecurityTamperingAttempt",
                EntityName = "FileEntry",
                Details = $"CẢNH BÁO BẢO MẬT: Người dùng cố gắng thay đổi UserId thành '{request.UserIdOverride}' khi tải lên tệp tin.",
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync(cancellationToken);
            return Result<FileEntryDto>.Failure("Không được phép thay đổi người dùng tải lên.");
        }

        currentTenantId = uploadContext.TenantId;
        var user = await _context.Users
            .Include(u => u.Tenant)
            .FirstOrDefaultAsync(u => u.Id == currentUserId.Value && u.IsActive, cancellationToken);

        if (user == null)
        {
            return Result<FileEntryDto>.Failure("Người dùng hiện tại không hợp lệ hoặc đã bị vô hiệu hóa.");
        }

        Guid? tenantId = currentTenantId;
        if (!tenantId.HasValue)
        {
            return Result<FileEntryDto>.Failure("Người dùng hiện tại chưa được liên kết với bất kỳ Tổ chức/Tenant nào.");
        }

        // BẢO MẬT: Chống giả mạo TenantId
        if (request.TenantIdOverride.HasValue && request.TenantIdOverride != tenantId)
        {
            _logger.LogWarning("Security Alert: User {UserId} attempted unauthorized TenantIdOverride to {OverrideTenantId}", currentUserId, request.TenantIdOverride);
            _context.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                UserId = currentUserId.Value,
                Action = "SecurityTamperingAttempt",
                EntityName = "FileEntry",
                Details = $"CẢNH BÁO BẢO MẬT: Người dùng cố gắng thay đổi TenantId thành '{request.TenantIdOverride}' khi tải lên tệp tin.",
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync(cancellationToken);
            return Result<FileEntryDto>.Failure("Không được phép thay đổi tenant tải lên.");
        }

        Guid userId = currentUserId.Value;

        // Kiểm tra Tenant còn hoạt động (IsActive)
        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == tenantId.Value && t.IsActive, cancellationToken);

        if (tenant == null)
        {
            return Result<FileEntryDto>.Failure("Tổ chức/Tenant không tồn tại hoặc đã bị khóa/vô hiệu hóa.");
        }

        // Drive resolution: FolderId → EnsureCanManageAsync; else → ResolveAsync
        DriveRef driveRef;
        Folder? targetFolder = null;
        if (request.FolderId.HasValue)
        {
            targetFolder = await _context.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == request.FolderId.Value && !f.IsDeleted, cancellationToken);
            if (targetFolder == null)
                return Result<FileEntryDto>.Failure("Thư mục đích không tồn tại hoặc bạn không có quyền truy cập.");
            try
            {
                driveRef = await _driveAccess.EnsureCanManageAsync(targetFolder.DriveKind, targetFolder.DriveOwnerId, cancellationToken);
            }
            catch (DriveAccessDeniedException ex)
            {
                return Result<FileEntryDto>.Failure(ex.Message);
            }
        }
        else
        {
            try
            {
                driveRef = await _driveAccess.ResolveAsync(request.Drive, request.DepartmentId, cancellationToken);
            }
            catch (DriveAccessDeniedException ex)
            {
                return Result<FileEntryDto>.Failure(ex.Message);
            }
        }

        // Guard handover lock for destination folder
        try { await _lockGuard.EnsureNotLockedAsync(request.FolderId, cancellationToken); }
        catch (CleanArchCqrs.Application.Common.Exceptions.BusinessRuleException ex)
        {
            return Result<FileEntryDto>.Failure(ex.Message);
        }

        // Pick quota allocation (validates quota / locks)
        QuotaAllocation allocation;
        try
        {
            allocation = await _quotaPlacement.PickAsync(driveRef, request.FileSize, cancellationToken);
        }
        catch (UploadQuotaExceededException ex)
        {
            return Result<FileEntryDto>.Failure(ex.Message);
        }

        // Load provider from allocation
        var provider = await _context.StorageProviders.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == allocation.StorageProviderId && p.IsActive, cancellationToken);
        if (provider == null)
            return Result<FileEntryDto>.Failure("Nhà cung cấp lưu trữ được phân bổ không tồn tại hoặc đã bị vô hiệu hóa.");

        // Làm sạch tên tệp tin chống Path Traversal và ký tự đặc biệt
        var safeFileName = Path.GetFileName(request.FileName);
        safeFileName = string.Join("_", safeFileName.Split(Path.GetInvalidFileNameChars()));
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            safeFileName = "unnamed_file";
        }

        // BƯỚC 2: Quét Virus (ClamAV)
        _logger.LogInformation("Scanning file {FileName} ({SizeBytes} bytes) with ClamAV...", safeFileName, request.FileSize);
        var scanResult = await _virusScannerService.ScanStreamAsync(request.FileStream, cancellationToken);

        if (!scanResult.ScanSucceeded || scanResult.IsInfected)
        {
            _logger.LogWarning("Malware detected in upload: {ThreatName}", scanResult.ThreatName);

            var malwareAuditLog = new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = userId,
                Action = scanResult.ThreatName?.StartsWith("SCAN_", StringComparison.Ordinal) == true
                    ? "VirusScanFailed" : "VirusDetected",
                EntityName = "FileEntry",
                Details = $"CẢNH BÁO BẢO MẬT: Phát hiện mã độc '{scanResult.ThreatName}' trong tệp tin '{safeFileName}'. Đã chặn tải lên.",
                CreatedAt = DateTime.UtcNow
            };
            _context.AuditLogs.Add(malwareAuditLog);
            await _context.SaveChangesAsync(cancellationToken);

            return Result<FileEntryDto>.Failure(
                scanResult.ThreatName?.StartsWith("SCAN_", StringComparison.Ordinal) == true
                    ? $"Dịch vụ quét mã độc chưa sẵn sàng hoặc gặp sự cố ({scanResult.ThreatName}). Quá trình tải lên bị chặn để đảm bảo an toàn."
                    : $"Phát hiện mã độc trong tệp tin: {scanResult.ThreatName}! Quá trình tải lên đã bị chặn.");
        }

        // BƯỚC 3: Tính Hash SHA-256
        if (request.FileStream.CanSeek)
        {
            request.FileStream.Position = 0;
        }

        using var sha256 = SHA256.Create();
        var hashBytes = await sha256.ComputeHashAsync(request.FileStream, cancellationToken);
        var hashHex = Convert.ToHexString(hashBytes).ToLowerInvariant();

        if (request.FileStream.CanSeek)
        {
            request.FileStream.Position = 0;
        }

        // BƯỚC 4: Định tuyến đến đúng Cloud Provider qua StorageServiceFactory
        _logger.LogInformation("Routing upload to provider: {ProviderName} ({ProviderType})", provider.Name, provider.Type);
        IStorageService storageService;
        try
        {
            storageService = _storageServiceFactory.CreateService(provider);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khởi tạo dịch vụ lưu trữ cho nhà cung cấp {ProviderName} ({ProviderType})", provider.Name, provider.Type);
            return Result<FileEntryDto>.Failure($"Lỗi cấu hình nhà cung cấp lưu trữ ({provider.Name}): {ex.Message}");
        }

        using var storageLease = storageService as IDisposable;
        if (request.ArchiveManifest is not null && storageService is not IRangeObjectStorage)
            return Result<FileEntryDto>.Failure("The selected provider does not support ZIP byte ranges.");

        var storageNode = request.FolderId.HasValue
            ? StorageNode.ForFolder(request.FolderId.Value)
            : StorageNode.DriveRoot(driveRef.Kind, driveRef.OwnerId);

        string destinationFolderId;
        try
        {
            destinationFolderId = await _externalFolderService.EnsureFolderAsync(
                provider, storageService, storageNode, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi kiểm tra/tạo thư mục lưu trữ trên nhà cung cấp {ProviderName}", provider.Name);
            var isTokenError = ex.Message.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("revoked", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                || ex.GetType().Name.Contains("TokenResponse", StringComparison.OrdinalIgnoreCase);

            if (isTokenError)
            {
                return Result<FileEntryDto>.Failure($"Lỗi kết nối nhà cung cấp lưu trữ ({provider.Name}): Mã ủy quyền đã hết hạn hoặc bị thu hồi. Vui lòng kết nối lại tài khoản lưu trữ.");
            }

            return Result<FileEntryDto>.Failure($"Lỗi kết nối nhà cung cấp lưu trữ ({provider.Name}): {ex.Message}");
        }

        if (storageService is not IIntentObjectStorage intentStorage)
            return Result<FileEntryDto>.Failure("Nhà cung cấp lưu trữ không hỗ trợ upload có thể khôi phục.");
        var fileId = Guid.NewGuid();
        var intent = new LegacyUploadIntent
        {
            TenantId = tenant.Id, UserId = userId, ProviderId = provider.Id,
            FileId = fileId, ParentFolderId = destinationFolderId,
            QuotaAllocationId = allocation.Id,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30)
        };
        _context.LegacyUploadIntents.Add(intent);
        await _context.SaveChangesAsync(cancellationToken);
        string storageKey;
        try
        {
            storageKey = await intentStorage.UploadForIntentAsync(
                request.FileStream,
                intent.Id,
                request.ContentType,
                destinationFolderId,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload file to cloud provider {ProviderName}", provider.Name);
            var isTokenError = ex.Message.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("revoked", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                || ex.GetType().Name.Contains("TokenResponse", StringComparison.OrdinalIgnoreCase);

            if (isTokenError)
            {
                return Result<FileEntryDto>.Failure($"Lỗi kết nối nhà cung cấp lưu trữ ({provider.Name}): Mã ủy quyền đã hết hạn hoặc bị thu hồi. Vui lòng kết nối lại tài khoản lưu trữ.");
            }

            return Result<FileEntryDto>.Failure($"Lỗi khi tải tệp tin lên nhà cung cấp lưu trữ ({provider.Name}): {ex.Message}");
        }

        // Uploader-Driven Retention: Người tải lên tự quyết định thời hạn lưu trữ (hoặc fallback mặc định 30 ngày)
        int retentionDays = request.RetentionDays.HasValue && request.RetentionDays.Value > 0
            ? request.RetentionDays.Value
            : 30;
        var expiresAt = DateTimeOffset.UtcNow.AddDays(retentionDays);

        // BƯỚC 5: Cập nhật CSDL trong Transaction an toàn & Bồi hoàn nếu thất bại
        var fileEntry = new FileEntry
        {
            ArchiveKind = request.ArchiveKind,
            OriginalSizeBytes = request.ArchiveKind is null ? null : request.ArchiveManifest!.Where(m => !m.IsDirectory).Sum(m => m.SizeBytes),
            Id = fileId,
            TenantId = tenant.Id,
            DepartmentId = user.DepartmentId,
            OwningDepartmentId = user.DepartmentId,
            OwnerId = userId,
            FolderId = request.FolderId,
            Name = request.LogicalName ?? safeFileName,
            StorageKey = storageKey,
            ContentType = request.ArchiveKind == "file" ? request.LogicalContentType ?? "application/octet-stream"
                : request.ArchiveKind is not null ? "application/x-clouddms-folder" : "application/octet-stream",
            SizeBytes = request.FileSize,
            Hash = hashHex,
            ScanStatus = "Clean",
            StorageProviderId = provider.Id,
            QuotaAllocationId = allocation.Id,
            DriveKind = driveRef.Kind,
            DriveOwnerId = driveRef.OwnerId,
            ExpiresAt = expiresAt,
            ExpiryWarningSentAt = null,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        var operationId = Guid.NewGuid();
        var operationKey = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"legacy-upload:{operationId:N}"))).ToLowerInvariant();
        try
        {
            await _coordinator.ExecuteAsync(new MutationRequest("global", operationKey, operationKey),
                userId, async token =>
                {
                    await _authorization.AssertCurrentAsync(uploadContext, authorizedUser, scopeStamps, token);
                    int claimed;
                    if (_context.Database.IsRelational())
                    {
                        claimed = await _context.LegacyUploadIntents.IgnoreQueryFilters()
                            .Where(i => i.Id == intent.Id && i.Status == "Pending"
                                && i.ExpiresAt > DateTimeOffset.UtcNow)
                            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, "Committed"), token);
                    }
                    else
                    {
                        var intentEntity = await _context.LegacyUploadIntents.IgnoreQueryFilters()
                            .FirstOrDefaultAsync(i => i.Id == intent.Id && i.Status == "Pending"
                                && i.ExpiresAt > DateTimeOffset.UtcNow, token);
                        if (intentEntity != null)
                        {
                            intentEntity.Status = "Committed";
                            claimed = 1;
                        }
                        else
                        {
                            claimed = 0;
                        }
                    }
                    if (claimed != 1)
                        throw new InvalidOperationException("Upload intent has expired.");
                    await _quota.ReserveAllocationAsync(allocation.Id, request.FileSize, token);
                    _context.FileEntries.Add(fileEntry);
                    if (request.ArchiveManifest is not null)
                    {
                        if (request.ArchiveKind is null) fileEntry.ContentType = "application/zip";
                        _context.ArchiveMembers.AddRange(request.ArchiveManifest.Select(m => new ArchiveMember
                        {
                            TenantId = tenant.Id, PackageFileId = fileEntry.Id, DocumentVersion = 1,
                            Path = m.Path, ParentPath = m.ParentPath, Name = m.Name,
                            IsDirectory = m.IsDirectory, SizeBytes = m.SizeBytes
                        }));
                    }
                    _context.FileContentVersions.Add(new FileContentVersion
                    {
                        TenantId = tenant.Id, FileId = fileEntry.Id, DocumentVersion = 1,
                        ObjectKey = storageKey, ProviderId = provider.Id,
                        ContentType = request.ArchiveManifest is null ? "application/octet-stream" : "application/zip", SizeBytes = request.FileSize,
                        Hash = hashHex, ScanStatus = CleanArchCqrs.Domain.Enums.FileScanStatus.Clean
                    });
                    // Gói nén cũng phải vào hàng đợi lập chỉ mục. Điều kiện cũ ở đây là
                    // `request.ArchiveManifest is null`, mà frontend đóng gói MỌI upload
                    // (zip-single, zip-package, tree) nên điều kiện đó luôn sai và chưa file nào
                    // từng được lập chỉ mục. DocumentIndexProcessor giờ trích text theo từng thành
                    // viên trong gói, nên chú thích cũ "indexed by their manifest" đã thành sự thật.
                    _context.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                    {
                        TenantId = tenant.Id, FileId = fileEntry.Id, DocumentVersion = 1,
                        EventType = "DocumentCreated", IdempotencyKey = operationKey,
                        Payload = "{}"
                    });
                    _context.AuditLogs.Add(new AuditLog
                    {
                        TenantId = tenant.Id, UserId = userId, Action = "Upload",
                        EntityName = "FileEntry", EntityId = fileEntry.Id,
                        Details = $"Tải lên '{request.FileName}' ({FormatBytes(request.FileSize)})."
                    });
                }, cancellationToken);
        }
        catch (UploadQuotaExceededException ex)
        {
            await _context.LegacyUploadIntents.IgnoreQueryFilters()
                .Where(i => i.Id == intent.Id && i.Status == "Pending")
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, "Abandoned"), CancellationToken.None);
            return Result<FileEntryDto>.Failure(ex.Message);
        }

        _logger.LogInformation("Successfully uploaded file {FileName} with ID {FileId} to {ProviderType}",
            safeFileName, fileEntry.Id, provider.Type);

        var dto = new FileEntryDto(
            fileEntry.Id,
            fileEntry.TenantId,
            fileEntry.OwnerId,
            user.FullName,
            fileEntry.FolderId,
            fileEntry.Name,
            fileEntry.StorageKey,
            fileEntry.ContentType,
            fileEntry.SizeBytes,
            fileEntry.Hash,
            fileEntry.ScanStatus,
            provider.Id,
            provider.Name,
            provider.Type.ToString(),
            fileEntry.CreatedAt,
            ExpiresAt: fileEntry.ExpiresAt, ArchiveKind: fileEntry.ArchiveKind, OriginalSizeBytes: fileEntry.OriginalSizeBytes
        );

        return Result<FileEntryDto>.Success(dto);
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
