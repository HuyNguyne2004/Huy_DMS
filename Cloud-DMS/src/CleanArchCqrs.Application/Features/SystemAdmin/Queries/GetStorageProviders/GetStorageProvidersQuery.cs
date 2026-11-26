using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetStorageProviders;

public record GetStorageProvidersQuery : IRequest<List<StorageProviderDto>>;

public class GetStorageProvidersQueryHandler : IRequestHandler<GetStorageProvidersQuery, List<StorageProviderDto>>
{
    private readonly IApplicationDbContext _context;

    public GetStorageProvidersQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<List<StorageProviderDto>> Handle(GetStorageProvidersQuery request, CancellationToken cancellationToken)
    {
        var providers = await _context.StorageProviders
            .OrderByDescending(sp => sp.CreatedAt)
            .ToListAsync(cancellationToken);

        // Σ GrantedBytes per provider for Tenant-level allocations.
        var allTenantAllocations = await _context.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant)
            .GroupBy(a => a.StorageProviderId)
            .Select(g => new { ProviderId = g.Key, GrantedBytes = g.Sum(a => a.GrantedBytes), TenantCount = g.Select(a => a.OwnerId).Distinct().Count() })
            .ToListAsync(cancellationToken);

        var tenantGrantsByProvider = allTenantAllocations.ToDictionary(x => x.ProviderId, x => x.GrantedBytes);
        var tenantCountMap = allTenantAllocations.ToDictionary(x => x.ProviderId, x => x.TenantCount);

        return providers.Select(p =>
        {
            var total = p.TotalCapacityBytes > 0 ? p.TotalCapacityBytes : ProviderCapacity.DefaultCapacityBytes;
            var grantedToTenants = tenantGrantsByProvider.GetValueOrDefault(p.Id, 0L);
            return new StorageProviderDto
            {
                Id = p.Id,
                Name = p.Name,
                Type = p.Type,
                TotalCapacityBytes = total,
                UsedCapacityBytes = p.UsedCapacityBytes,
                ExternalUsedBytes = p.ExternalUsedBytes,
                SystemUsedBytes = p.UsedCapacityBytes + p.MigrationRetainedBytes,
                MigrationReservedBytes = p.MigrationReservedBytes,
                MigrationReservedGrantBytes = p.MigrationReservedGrantBytes,
                MigrationRetainedBytes = p.MigrationRetainedBytes,
                MigrationReadOnly = p.MigrationReadOnly,
                AvailableToGrantBytes = ProviderCapacity.AvailableForGrant(p, grantedToTenants),
                AllocatedToTenantsBytes = grantedToTenants,
                RootFolderId = p.RootFolderId,
                AccountEmail = p.AccountEmail,
                IsActive = p.IsActive,
                Status = p.Status,
                LastSyncAt = p.LastSyncAt,
                CreatedAt = p.CreatedAt,
                TenantsCount = tenantCountMap.GetValueOrDefault(p.Id, 0)
            };
        }).ToList();
    }
}
