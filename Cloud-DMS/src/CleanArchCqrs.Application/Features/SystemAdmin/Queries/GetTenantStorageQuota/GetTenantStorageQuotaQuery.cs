using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetTenantStorageQuota;

public record GetTenantStorageQuotaQuery(Guid TenantId) : IRequest<TenantStorageQuotaDto?>;

public class GetTenantStorageQuotaQueryHandler : IRequestHandler<GetTenantStorageQuotaQuery, TenantStorageQuotaDto?>
{
    private readonly IApplicationDbContext _context;

    public GetTenantStorageQuotaQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<TenantStorageQuotaDto?> Handle(GetTenantStorageQuotaQuery request, CancellationToken cancellationToken)
    {
        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
            return null;

        var totalAllocatedToDepts = await _context.Departments
            .Where(d => d.TenantId == request.TenantId)
            .SumAsync(d => d.QuotaBytes, cancellationToken);

        var unallocatedQuota = Math.Max(0, tenant.StorageQuotaBytes - totalAllocatedToDepts);

        var allocations = await _context.QuotaAllocations
            .Include(a => a.StorageProvider)
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == request.TenantId)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(cancellationToken);

        var firstAlloc = allocations.FirstOrDefault();

        return new TenantStorageQuotaDto
        {
            TenantId = tenant.Id,
            TenantName = tenant.Name,
            TenantCode = tenant.Code,
            StorageProviderId = firstAlloc?.StorageProviderId,
            StorageProviderName = firstAlloc?.StorageProvider?.Name,
            StorageProviderType = firstAlloc?.StorageProvider?.Type,
            StorageQuotaBytes = tenant.StorageQuotaBytes,
            StorageUsedBytes = unallocatedQuota,
            AllocatedToDepartmentsBytes = totalAllocatedToDepts,
            UnallocatedBytes = unallocatedQuota,
            ActualStorageUsedBytes = tenant.StorageUsedBytes,
            Allocations = allocations.Select(a => new TenantQuotaAllocationDto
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
