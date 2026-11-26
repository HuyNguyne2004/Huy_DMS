using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public class LocalStorageService : IStorageService, IIntentObjectStorage, IRangeObjectStorage
{
    private readonly string _basePath;

    public async Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
    {
        var stream = await DownloadFileAsync(key, ct);
        try
        {
            if (offset < 0 || length <= 0 || offset > stream.Length - length)
                throw new InvalidDataException("Invalid local object range.");
            stream.Position = offset;
            return new CleanArchCqrs.Infrastructure.Archives.LimitedReadStream(stream, length);
        }
        catch { await stream.DisposeAsync(); throw; }
    }

    public LocalStorageService(string basePath)
    {
        _basePath = basePath;
        if (!Directory.Exists(_basePath))
        {
            Directory.CreateDirectory(_basePath);
        }
    }

    public async Task<string> UploadFileAsync(Stream stream, string fileName, string contentType, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        var targetDir = string.IsNullOrEmpty(parentFolderId) 
            ? _basePath 
            : Path.Combine(_basePath, parentFolderId);

        var fullTargetDir = Path.GetFullPath(targetDir);
        var fullBasePath = Path.GetFullPath(_basePath);
        if (!fullTargetDir.StartsWith(fullBasePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Đường dẫn lưu trữ thư mục không hợp lệ.");
        }

        if (!Directory.Exists(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        // Chống Path Traversal: Chỉ lấy tên file thuần và loại bỏ ký tự không hợp lệ
        var safeName = Path.GetFileName(fileName);
        safeName = string.Join("_", safeName.Split(Path.GetInvalidFileNameChars()));
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "unnamed_file";
        }

        var uniqueFileName = $"{Guid.NewGuid()}_{safeName}";
        var filePath = Path.Combine(targetDir, uniqueFileName);

        var fullFilePath = Path.GetFullPath(filePath);
        if (!fullFilePath.StartsWith(fullBasePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Đường dẫn tệp tin không hợp lệ.");
        }

        using var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, true);
        await stream.CopyToAsync(fileStream, cancellationToken);

        return Path.GetRelativePath(_basePath, filePath).Replace('\\', '/');
    }

    public async Task<string> UploadForIntentAsync(Stream stream, Guid intentId, string contentType,
        string? parentFolderId, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(_basePath, "legacy");
        Directory.CreateDirectory(directory);
        var key = $"legacy/{intentId:N}";
        await using var output = new FileStream(Path.Combine(directory, intentId.ToString("N")),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await stream.CopyToAsync(output, cancellationToken);
        return key;
    }

    public Task<IReadOnlyList<string>> FindIntentObjectsAsync(Guid intentId,
        string? parentFolderId, CancellationToken cancellationToken)
    {
        var key = $"legacy/{intentId:N}";
        IReadOnlyList<string> result = File.Exists(Path.Combine(_basePath, "legacy", intentId.ToString("N")))
            ? new[] { key } : Array.Empty<string>();
        return Task.FromResult(result);
    }

    public Task<Stream> DownloadFileAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var filePath = Path.Combine(_basePath, storageKey);
        var fullFilePath = Path.GetFullPath(filePath);
        var fullBasePath = Path.GetFullPath(_basePath);
        if (!fullFilePath.StartsWith(fullBasePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Đường dẫn tệp tin không hợp lệ.");
        }

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Local file not found", filePath);
        }

        Stream fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Task.FromResult(fileStream);
    }

    public Task<bool> DeleteFileAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var filePath = Path.Combine(_basePath, storageKey);
        var fullFilePath = Path.GetFullPath(filePath);
        var fullBasePath = Path.GetFullPath(_basePath);
        if (!fullFilePath.StartsWith(fullBasePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Đường dẫn tệp tin không hợp lệ.");
        }

        if (File.Exists(filePath))
        {
            File.Delete(filePath);
            return Task.FromResult(true);
        }
        return Task.FromResult(false);
    }

    public Task<StorageQuotaDto> GetProviderQuotaAsync(CancellationToken cancellationToken = default)
    {
        var driveInfo = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_basePath)) ?? "C:\\");
        long total = driveInfo.TotalSize;
        long free = driveInfo.AvailableFreeSpace;
        long used = total - free;

        return Task.FromResult(new StorageQuotaDto(total, used, free));
    }

    public Task<string> CreateFolderAsync(string folderName, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        var targetDir = string.IsNullOrEmpty(parentFolderId) 
            ? Path.Combine(_basePath, folderName) 
            : Path.Combine(_basePath, parentFolderId, folderName);

        if (!Directory.Exists(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        return Task.FromResult(Path.GetRelativePath(_basePath, targetDir).Replace('\\', '/'));
    }

    public Task<string?> FindFolderIdByNameAsync(string folderName, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        var targetDir = string.IsNullOrEmpty(parentFolderId)
            ? Path.Combine(_basePath, folderName)
            : Path.Combine(_basePath, parentFolderId, folderName);

        var fullTargetDir = Path.GetFullPath(targetDir);
        if (!fullTargetDir.StartsWith(Path.GetFullPath(_basePath), StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(fullTargetDir))
        {
            return Task.FromResult<string?>(null);
        }

        return Task.FromResult<string?>(Path.GetRelativePath(_basePath, targetDir).Replace('\\', '/'));
    }

    /// <summary>Returns true when the relative path segment escapes the base directory.</summary>
    private static bool IsOutsideBase(string relative) =>
        relative == ".." ||
        relative.StartsWith(".." + Path.DirectorySeparatorChar) ||
        relative.StartsWith(".." + Path.AltDirectorySeparatorChar) ||
        Path.IsPathRooted(relative);

    public Task MoveItemAsync(string itemId, string newParentFolderId, CancellationToken cancellationToken = default)
    {
        var fullBasePath = Path.GetFullPath(_basePath);
        var sourcePath = Path.GetFullPath(Path.Combine(_basePath, itemId));
        var sourceRelative = Path.GetRelativePath(fullBasePath, sourcePath);
        if (IsOutsideBase(sourceRelative))
        {
            throw new InvalidOperationException("Đường dẫn nguồn không hợp lệ.");
        }

        var destDir = Path.GetFullPath(Path.Combine(_basePath, newParentFolderId));
        var destRelative = Path.GetRelativePath(fullBasePath, destDir);
        if (IsOutsideBase(destRelative))
        {
            throw new InvalidOperationException("Đường dẫn đích không nằm trong thư mục cơ sở.");
        }

        var itemName = Path.GetFileName(sourcePath);
        var destPath = Path.Combine(destDir, itemName);

        if (Directory.Exists(sourcePath))
        {
            Directory.Move(sourcePath, destPath);
        }
        else if (File.Exists(sourcePath))
        {
            File.Move(sourcePath, destPath);
        }
        else
        {
            throw new FileNotFoundException("Không tìm thấy item để di chuyển.", sourcePath);
        }

        return Task.CompletedTask;
    }

    public Task DeleteFolderAsync(string folderId, CancellationToken cancellationToken = default)
    {
        var fullBasePath = Path.GetFullPath(_basePath);
        var folderPath = Path.GetFullPath(Path.Combine(_basePath, folderId));

        // Guard against deleting the base directory itself (normalize trailing separators before comparing)
        var normalizedFolder = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedBase   = fullBasePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var relative = Path.GetRelativePath(fullBasePath, folderPath);
        if (string.Equals(normalizedFolder, normalizedBase, StringComparison.OrdinalIgnoreCase) || relative == ".")
        {
            throw new InvalidOperationException("Không thể xoá thư mục gốc.");
        }

        if (IsOutsideBase(relative))
        {
            throw new InvalidOperationException("Đường dẫn folder không hợp lệ.");
        }

        if (Directory.Exists(folderPath))
        {
            Directory.Delete(folderPath, recursive: true);
        }
        // Not found = success (no-op)

        return Task.CompletedTask;
    }
}
