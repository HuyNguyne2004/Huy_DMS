using System;
using System.Collections.Generic;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.TenantAdmin.DTOs;

public class FileCategoryBreakdownDto
{
    public long DocumentsBytes { get; set; }
    public int DocumentsCount { get; set; }

    public long MediaBytes { get; set; }
    public int MediaCount { get; set; }

    public long ArchivesBytes { get; set; }
    public int ArchivesCount { get; set; }

    public long OthersBytes { get; set; }
    public int OthersCount { get; set; }
}

public class TenantOverviewSummaryDto
{
    public Guid TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public string TenantCode { get; set; } = string.Empty;
    public bool IsActive { get; set; }

    public Guid? StorageProviderId { get; set; }
    public string? StorageProviderName { get; set; }
    public StorageProviderType? StorageProviderType { get; set; }

    // Quota metrics
    public long StorageQuotaBytes { get; set; }
    public long AllocatedToDepartmentsBytes { get; set; }
    public long UnallocatedBytes { get; set; }
    public long AvailableBytes => UnallocatedBytes;
    public double UsagePercentage { get; set; }

    // Aggregated counts
    public int UsersCount { get; set; }
    public int DepartmentsCount { get; set; }
    public int TotalFilesCount { get; set; }
    public long ActualStorageUsedBytes { get; set; }

    // File categories breakdown for charts
    public FileCategoryBreakdownDto FileCategories { get; set; } = new();

    // Multi-provider storage quota allocations
    public List<TenantQuotaAllocationDto> Allocations { get; set; } = new();
}
