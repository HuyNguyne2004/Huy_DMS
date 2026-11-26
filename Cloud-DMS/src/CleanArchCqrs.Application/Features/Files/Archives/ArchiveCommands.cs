using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Files.Queries.DownloadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Archives;

public sealed record UploadArchiveCommand(IReadOnlyList<ArchiveSource> Files, IReadOnlyList<string> Directories,
    string Name, Guid? FolderId, bool Store, DriveKind Drive = DriveKind.Personal,
    Guid? DepartmentId = null, bool Transparent = false, string? OriginalContentType = null) : IRequest<Result<FileEntryDto>>;

public sealed class UploadArchiveCommandHandler(UploadAuthorization authorization, IZipPackageBuilder builder, ISender sender)
    : IRequestHandler<UploadArchiveCommand, Result<FileEntryDto>>
{
    /// <summary>@ears .sdd/features/files/archive-transfers/SPEC.md#REQ-ARCHIVE-01</summary>
    public async Task<Result<FileEntryDto>> Handle(UploadArchiveCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 255
            || !request.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            || request.Name.Contains('/') || request.Name.Contains('\\') || request.Name.Contains(".."))
            return Result<FileEntryDto>.Failure("Supply a valid .zip package name.");
        await authorization.RequireAsync(request.FolderId, null, ct);
        var built = await builder.BuildAsync(request.Files, request.Directories, request.Store, ct);
        var folderRoot = request.Directories.FirstOrDefault()?.Split('/')[0]
            ?? request.Files.FirstOrDefault()?.Path.Split('/').FirstOrDefault();
        var isFolder = request.Directories.Count > 0 || request.Files.Any(f => f.Path.Contains('/'));
        var kind = isFolder ? "folder" : request.Files.Count == 1 ? "file" : "batch";
        var logicalName = kind == "file" ? request.Files[0].Path
            : kind == "folder" ? folderRoot : "Uploaded files";
        logicalName = logicalName?.Normalize(System.Text.NormalizationForm.FormC);
        await using var content = built.Content;
        return await sender.Send(new UploadFileCommand
        {
            FileStream = content, FileSize = content.Length, FileName = request.Name,
            ContentType = "application/zip", FolderId = request.FolderId, ArchiveManifest = built.Members,
            Drive = request.Drive, DepartmentId = request.DepartmentId,
            ArchiveKind = request.Transparent ? kind : null,
            LogicalName = request.Transparent ? logicalName : null,
            LogicalContentType = request.Transparent && kind == "file" ? request.OriginalContentType : null
        }, ct);
    }
}

public sealed record GetArchiveTreeQuery(Guid FileId) : IRequest<Result<IReadOnlyList<ArchiveMember>>>, ISensitiveReadRequest;
public sealed class GetArchiveTreeQueryHandler(IApplicationDbContext db, IFileAccessContextResolver resolver, IFileAccessService access)
    : IRequestHandler<GetArchiveTreeQuery, Result<IReadOnlyList<ArchiveMember>>>
{
    /// <summary>@ears .sdd/features/files/archive-transfers/SPEC.md#REQ-ARCHIVE-02</summary>
    public async Task<Result<IReadOnlyList<ArchiveMember>>> Handle(GetArchiveTreeQuery request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        var grant = await access.CheckAsync(context, request.FileId, PermissionNames.FileRead, ct);
        if (grant is null) return Result<IReadOnlyList<ArchiveMember>>.Failure("Package is unavailable or access is denied.");
        var members = await db.ArchiveMembers.IgnoreQueryFilters().AsNoTracking().Where(m =>
            m.TenantId == context.TenantId && m.PackageFileId == request.FileId && m.DocumentVersion == grant.DocumentVersion)
            .OrderByDescending(m => m.IsDirectory).ThenBy(m => m.Path).Take(10001).ToArrayAsync(ct);
        if (members.Length is 0 or > 10000) return Result<IReadOnlyList<ArchiveMember>>.Failure("Package manifest is unavailable.");
        await access.AssertStillValidAsync(context, new[] { grant }, ct);
        return Result<IReadOnlyList<ArchiveMember>>.Success(members);
    }
}

public sealed record DownloadArchiveMemberQuery(Guid FileId, Guid MemberId)
    : IRequest<Result<DownloadFileResult>>, ISensitiveReadRequest;

public sealed class DownloadArchiveMemberQueryHandler(IApplicationDbContext db, IFileAccessContextResolver resolver,
    IFileAccessService access, IStorageServiceFactory storageFactory, IZipRangeExtractor extractor)
    : IRequestHandler<DownloadArchiveMemberQuery, Result<DownloadFileResult>>
{
    /// <summary>@ears .sdd/features/files/archive-transfers/SPEC.md#REQ-ARCHIVE-04</summary>
    public async Task<Result<DownloadFileResult>> Handle(DownloadArchiveMemberQuery request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        var grant = await access.CheckAsync(context, request.FileId, PermissionNames.FileRead, ct);
        if (grant is null) return Result<DownloadFileResult>.Failure("Package is unavailable or access is denied.");
        var member = await db.ArchiveMembers.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(m =>
            m.Id == request.MemberId && m.PackageFileId == request.FileId && m.TenantId == context.TenantId
            && m.DocumentVersion == grant.DocumentVersion && !m.IsDirectory, ct);
        var content = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(v =>
            v.TenantId == context.TenantId && v.FileId == request.FileId && v.DocumentVersion == grant.DocumentVersion
            && v.ScanStatus == FileScanStatus.Clean, ct);
        if (member is null || content is null) return Result<DownloadFileResult>.Failure("Package member is unavailable.");
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == content.ProviderId && p.IsActive, ct);
        if (provider is null)
            return Result<DownloadFileResult>.Failure("Storage does not support selective extraction.");
        var storage = storageFactory.CreateService(provider);
        if (storage is not IRangeObjectStorage ranged)
        {
            (storage as IDisposable)?.Dispose();
            return Result<DownloadFileResult>.Failure("Storage does not support selective extraction.");
        }
        Stream stream;
        try
        {
            stream = new OwnedReadStream(await extractor.OpenEntryAsync(ranged, content.ObjectKey, content.SizeBytes,
                member.Path, member.SizeBytes, ct), storage as IDisposable);
        }
        catch { (storage as IDisposable)?.Dispose(); throw; }
        try
        {
            await access.AssertStillValidAsync(context, new[] { grant }, ct);
            if (!await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking().AnyAsync(v =>
                v.TenantId == context.TenantId && v.FileId == request.FileId && v.DocumentVersion == grant.DocumentVersion
                && v.ObjectKey == content.ObjectKey && v.ScanStatus == FileScanStatus.Clean, ct)
                || !await db.StorageProviders.IgnoreQueryFilters().AnyAsync(p => p.Id == content.ProviderId && p.IsActive, ct))
            {
                await stream.DisposeAsync();
                return Result<DownloadFileResult>.Failure("Package changed during download.");
            }
            return Result<DownloadFileResult>.Success(new(stream, member.Name, "application/octet-stream"));
        }
        catch { await stream.DisposeAsync(); throw; }
    }
}
