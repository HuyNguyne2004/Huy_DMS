using System.Security.Cryptography;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ReplaceDocumentFile;

/// <summary>
/// Handler thay thế tệp mới cho tài liệu: Xóa vĩnh viễn tệp cũ trên Cloud S3 / Google Drive,
/// ghi Outbox fallback nếu mạng lỗi, đồng bộ thư mục cha và BẢO TOÀN 100% siêu dữ liệu FileMetadata.
/// </summary>
public class ReplaceDocumentFileCommandHandler : IRequestHandler<ReplaceDocumentFileCommand, Result<DocumentFileReplacedDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IVirusScannerService _virusScannerService;
    private readonly IExternalFolderService _externalFolderService;
    private readonly ILogger<ReplaceDocumentFileCommandHandler> _logger;

    public ReplaceDocumentFileCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IStorageServiceFactory storageServiceFactory,
        IVirusScannerService virusScannerService,
        IExternalFolderService externalFolderService,
        ILogger<ReplaceDocumentFileCommandHandler> logger)
    {
        _context = context;
        _currentUserService = currentUserService;
        _storageServiceFactory = storageServiceFactory;
        _virusScannerService = virusScannerService;
        _externalFolderService = externalFolderService;
        _logger = logger;
    }

    public async Task<Result<DocumentFileReplacedDto>> Handle(ReplaceDocumentFileCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserId;
        if (!currentUserId.HasValue)
        {
            return Result<DocumentFileReplacedDto>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng.");
        }

        // 1. Tìm bản ghi FileEntry cùng FileMetadata
        var fileEntry = await _context.FileEntries
            .Include(f => f.Metadata)
            .FirstOrDefaultAsync(f => f.Id == request.FileId && !f.IsDeleted, cancellationToken);

        if (fileEntry == null)
        {
            return Result<DocumentFileReplacedDto>.Failure("Tài liệu không tồn tại hoặc đã bị xóa.");
        }

        // 2. Kiểm tra quyền sở hữu (Anti-IDOR)
        if (fileEntry.OwnerId != currentUserId.Value && _currentUserService.Role != "TenantAdmin")
        {
            return Result<DocumentFileReplacedDto>.Failure("Bạn không có quyền thay thế tệp tin của tài liệu này.");
        }

        // 3. Quét mã độc ClamAV và tính mã băm SHA-256 cho tệp mới
        using var memoryStream = new MemoryStream();
        await request.NewFileStream.CopyToAsync(memoryStream, cancellationToken);
        memoryStream.Position = 0;

        try
        {
            var scanResult = await _virusScannerService.ScanStreamAsync(memoryStream, cancellationToken);
            if (scanResult.IsInfected)
            {
                return Result<DocumentFileReplacedDto>.Failure($"Tệp tin mới tải lên chứa mã độc ({scanResult.ThreatName}) và đã bị từ chối.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi quét mã độc ClamAV cho tệp thay thế của tài liệu {FileId}.", fileEntry.Id);
            return Result<DocumentFileReplacedDto>.Failure("Hệ thống kiểm tra an toàn tệp tin tạm thời không khả dụng. Vui lòng thử lại sau.");
        }

        memoryStream.Position = 0;
        using var sha256 = SHA256.Create();
        var hashBytes = await sha256.ComputeHashAsync(memoryStream, cancellationToken);
        var newHash = Convert.ToHexString(hashBytes).ToLowerInvariant();

        // 4. Lấy Storage Provider phù hợp để tải tệp mới lên Cloud
        var provider = await _context.StorageProviders
            .FirstOrDefaultAsync(p => p.Id == fileEntry.StorageProviderId && p.IsActive, cancellationToken)
            ?? await _context.StorageProviders.FirstOrDefaultAsync(p => p.IsActive, cancellationToken);

        if (provider == null)
        {
            return Result<DocumentFileReplacedDto>.Failure("Không tìm thấy nhà cung cấp lưu trữ đám mây khả dụng.");
        }

        var storageService = _storageServiceFactory.CreateService(provider);
        memoryStream.Position = 0;

        // Làm sạch tên tệp mới
        var safeFileName = Path.GetFileName(request.NewFileName);
        safeFileName = string.Join("_", safeFileName.Split(Path.GetInvalidFileNameChars()));
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            safeFileName = "unnamed_file";
        }

        // 5. Xác định thư mục đích trên Cloud Provider (đặc biệt là Google Drive / OneDrive)
        string? destinationFolderId = null;
        try
        {
            var storageNode = fileEntry.FolderId.HasValue
                ? StorageNode.ForFolder(fileEntry.FolderId.Value)
                : StorageNode.DriveRoot(fileEntry.DriveKind, fileEntry.DriveOwnerId);

            destinationFolderId = await _externalFolderService.EnsureFolderAsync(
                provider, storageService, storageNode, cancellationToken);

            _logger.LogInformation("Xác định thành công thư mục đích {FolderId} trên Cloud Provider cho tệp thay thế {FileId}",
                destinationFolderId, fileEntry.Id);
        }
        catch (Exception folderEx)
        {
            _logger.LogWarning(folderEx, "Không thể xác định external folder cho tệp {FileId}. Sẽ thử tải trực tiếp.", fileEntry.Id);
        }

        // 6. Tải tệp mới lên đúng thư mục cha trên Cloud Provider
        string newStorageKey;
        try
        {
            newStorageKey = await storageService.UploadFileAsync(
                memoryStream,
                safeFileName,
                request.NewContentType,
                destinationFolderId,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi đẩy tệp mới lên Cloud Storage cho tài liệu {FileId}.", fileEntry.Id);
            return Result<DocumentFileReplacedDto>.Failure($"Lỗi khi tải tệp mới lên kho lưu trữ: {ex.Message}");
        }

        // 7. XÓA VĨNH VIỄN TỆP CŨ TRÊN CLOUD STORAGE (Zero-Version Waste)
        var oldStorageKey = fileEntry.StorageKey;
        if (!string.IsNullOrWhiteSpace(oldStorageKey) && oldStorageKey != newStorageKey)
        {
            try
            {
                await storageService.DeleteFileAsync(oldStorageKey, cancellationToken);
                _logger.LogInformation("Đã xóa vĩnh viễn tệp cũ trên Cloud Storage với StorageKey: {StorageKey}", oldStorageKey);
            }
            catch (Exception delEx)
            {
                _logger.LogWarning(delEx, "Lỗi mạng khi xóa tệp cũ {OldKey} trên Cloud Storage. Ghi Outbox để tiến trình nền xóa bù.", oldStorageKey);
                _context.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                {
                    Id = Guid.NewGuid(),
                    TenantId = fileEntry.TenantId,
                    FileId = fileEntry.Id,
                    DocumentVersion = fileEntry.DocumentVersion,
                    EventType = "FileReplacedCleanup",
                    Payload = oldStorageKey,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        // 8. Cập nhật bù trừ hạn mức Quota (nếu có allocation)
        if (fileEntry.QuotaAllocationId.HasValue)
        {
            try
            {
                var allocation = await _context.QuotaAllocations
                    .FirstOrDefaultAsync(q => q.Id == fileEntry.QuotaAllocationId.Value, cancellationToken);
                if (allocation != null)
                {
                    var sizeDiff = request.NewFileSize - fileEntry.SizeBytes;
                    allocation.UsedBytes = Math.Max(0, allocation.UsedBytes + sizeDiff);
                }
            }
            catch (Exception qEx)
            {
                _logger.LogWarning(qEx, "Không thể cập nhật bù trừ Quota cho tệp {FileId}.", fileEntry.Id);
            }
        }

        // 9. CẬP NHẬT THÔNG TIN VẬT LÝ MỚI VÀ BẢO TOÀN NGUYÊN VẸN FileMetadata 100%
        fileEntry.StorageKey = newStorageKey;
        fileEntry.SizeBytes = request.NewFileSize;
        fileEntry.Hash = newHash;
        fileEntry.ContentType = request.NewContentType;
        fileEntry.Name = safeFileName;
        fileEntry.DocumentVersion += 1;
        fileEntry.SetUpdatedAt();

        // 10. GHI NHẬN PHIÊN BẢN NỘI DUNG MỚI ĐÃ QUÉT SẠCH VÀO FileContentVersions
        _context.FileContentVersions.Add(new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = fileEntry.TenantId,
            FileId = fileEntry.Id,
            DocumentVersion = fileEntry.DocumentVersion,
            ObjectKey = newStorageKey,
            ProviderId = provider.Id,
            ContentType = request.NewContentType,
            SizeBytes = request.NewFileSize,
            Hash = newHash,
            ScanStatus = FileScanStatus.Clean
        });

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Thay thế tệp mới thành công cho tài liệu {FileId}. Metadata được giữ nguyên 100%.", fileEntry.Id);

        return Result<DocumentFileReplacedDto>.Success(new DocumentFileReplacedDto(
            fileEntry.Id,
            fileEntry.Name,
            fileEntry.SizeBytes,
            fileEntry.Hash,
            DateTimeOffset.UtcNow
        ));
    }
}
