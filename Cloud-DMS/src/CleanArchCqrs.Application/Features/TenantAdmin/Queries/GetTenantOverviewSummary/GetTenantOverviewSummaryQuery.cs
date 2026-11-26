using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantOverviewSummary;

public record GetTenantOverviewSummaryQuery(Guid TenantId) : IRequest<TenantOverviewSummaryDto?>;

public class GetTenantOverviewSummaryQueryHandler : IRequestHandler<GetTenantOverviewSummaryQuery, TenantOverviewSummaryDto?>
{
    private readonly IApplicationDbContext _context;

    public GetTenantOverviewSummaryQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<TenantOverviewSummaryDto?> Handle(GetTenantOverviewSummaryQuery request, CancellationToken cancellationToken)
    {
        var tenant = await _context.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
            return null;

        var allocations = await _context.QuotaAllocations
            .AsNoTracking()
            .Include(a => a.StorageProvider)
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == request.TenantId)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(cancellationToken);

        var firstAlloc = allocations.FirstOrDefault();

        var totalAllocatedToDepts = await _context.Departments
            .Where(d => d.TenantId == request.TenantId)
            .SumAsync(d => d.QuotaBytes, cancellationToken);

        var departmentsCount = await _context.Departments
            .CountAsync(d => d.TenantId == request.TenantId, cancellationToken);

        var usersCount = await _context.Users
            .CountAsync(u => u.TenantId == request.TenantId, cancellationToken);

        var files = await _context.FileEntries
            .AsNoTracking()
            .Where(f => f.TenantId == request.TenantId && !f.IsDeleted)
            .Select(f => new { f.Name, f.ContentType, f.SizeBytes })
            .ToListAsync(cancellationToken);

        var categoryBreakdown = new FileCategoryBreakdownDto();
        long actualFilesBytes = 0;

        foreach (var file in files)
        {
            actualFilesBytes += file.SizeBytes;
            var ext = Path.GetExtension(file.Name)?.TrimStart('.').ToLowerInvariant() ?? string.Empty;
            var mime = (file.ContentType ?? string.Empty).ToLowerInvariant();

            if (mime.Contains("pdf") || mime.Contains("word") || mime.Contains("text") ||
                ext is "pdf" or "doc" or "docx" or "txt" or "rtf" or "odt" or "xlsx" or "xls" or "csv" or "pptx" or "ppt")
            {
                categoryBreakdown.DocumentsBytes += file.SizeBytes;
                categoryBreakdown.DocumentsCount++;
            }
            else if (mime.Contains("image") || mime.Contains("video") || mime.Contains("audio") ||
                     ext is "png" or "jpg" or "jpeg" or "gif" or "svg" or "webp" or "mp4" or "mov" or "avi" or "mp3" or "wav")
            {
                categoryBreakdown.MediaBytes += file.SizeBytes;
                categoryBreakdown.MediaCount++;
            }
            else if (ext is "zip" or "rar" or "7z" or "tar" or "gz" || mime.Contains("zip") || mime.Contains("compressed"))
            {
                categoryBreakdown.ArchivesBytes += file.SizeBytes;
                categoryBreakdown.ArchivesCount++;
            }
            else
            {
                categoryBreakdown.OthersBytes += file.SizeBytes;
                categoryBreakdown.OthersCount++;
            }
        }

        var unallocatedQuota = Math.Max(0, tenant.StorageQuotaBytes - totalAllocatedToDepts);
        var usagePercentage = tenant.StorageQuotaBytes > 0
            ? Math.Round((double)totalAllocatedToDepts / tenant.StorageQuotaBytes * 100, 2)
            : 0;

        return new TenantOverviewSummaryDto
        {
            TenantId = tenant.Id,
            TenantName = tenant.Name,
            TenantCode = tenant.Code,
            IsActive = tenant.IsActive,
            StorageProviderId = firstAlloc?.StorageProviderId,
            StorageProviderName = firstAlloc?.StorageProvider?.Name,
            StorageProviderType = firstAlloc?.StorageProvider?.Type,
            StorageQuotaBytes = tenant.StorageQuotaBytes,
            AllocatedToDepartmentsBytes = totalAllocatedToDepts,
            UnallocatedBytes = unallocatedQuota,
            UsagePercentage = usagePercentage,
            DepartmentsCount = departmentsCount,
            UsersCount = usersCount,
            TotalFilesCount = files.Count,
            ActualStorageUsedBytes = Math.Max(tenant.StorageUsedBytes, actualFilesBytes),
            FileCategories = categoryBreakdown,
            Allocations = allocations.Select(a => new CleanArchCqrs.Application.Features.SystemAdmin.DTOs.TenantQuotaAllocationDto
            {
                AllocationId = a.Id,
                StorageProviderId = a.StorageProviderId,
                StorageProviderName = a.StorageProvider?.Name,
                StorageProviderType = a.StorageProvider?.Type,
                GrantedBytes = a.GrantedBytes,
                AllocatedToChildrenBytes = a.AllocatedToChildrenBytes,
                UsedBytes = a.UsedBytes,
                CreatedAt = a.CreatedAt
            }).ToList()
        };
    }
}
