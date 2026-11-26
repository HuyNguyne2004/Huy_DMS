using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;

namespace CleanArchCqrs.Application.Features.Files.Commands.UploadFile;

public record UploadFileCommand : IRequest<Result<FileEntryDto>>
{
    public required Stream FileStream { get; init; }
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required long FileSize { get; init; }
    public Guid? FolderId { get; init; }
    public string? ArchiveKind { get; init; }
    public string? LogicalName { get; init; }
    public string? LogicalContentType { get; init; }
    public IReadOnlyList<CleanArchCqrs.Application.Common.Interfaces.ArchiveManifestItem>? ArchiveManifest { get; init; }
    public Guid? TenantIdOverride { get; init; }
    public Guid? UserIdOverride { get; init; }

    /// <summary>Which drive to upload to (Personal or DepartmentShared).</summary>
    public DriveKind Drive { get; init; } = DriveKind.Personal;

    /// <summary>Department for DepartmentShared uploads. Ignored for Personal.</summary>
    public Guid? DepartmentId { get; init; }

    /// <summary>Số ngày lưu trữ tệp tin do người tải lên tự quyết định (tuỳ chọn, >= 1).</summary>
    public int? RetentionDays { get; init; }
}
