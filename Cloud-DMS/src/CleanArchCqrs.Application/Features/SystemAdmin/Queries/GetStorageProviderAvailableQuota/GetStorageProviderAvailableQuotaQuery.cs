using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetStorageProviderAvailableQuota;

public record GetStorageProviderAvailableQuotaQuery(Guid ProviderId) : IRequest<StorageProviderAvailableQuotaDto?>;

public class GetStorageProviderAvailableQuotaQueryHandler : IRequestHandler<GetStorageProviderAvailableQuotaQuery, StorageProviderAvailableQuotaDto?>
{
    private readonly IApplicationDbContext _context;

    public GetStorageProviderAvailableQuotaQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<StorageProviderAvailableQuotaDto?> Handle(GetStorageProviderAvailableQuotaQuery request, CancellationToken cancellationToken)
    {
        var provider = await _context.StorageProviders
            .FirstOrDefaultAsync(sp => sp.Id == request.ProviderId, cancellationToken);

        if (provider == null)
            return null;

        // Σ GrantedBytes của các phần Tenant-level trên tài khoản này.
        var providerId = request.ProviderId;
        var grantedToTenants = await _context.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.StorageProviderId == providerId)
            .SumAsync(a => a.GrantedBytes, cancellationToken);

        var availableToAllocate = ProviderCapacity.AvailableForGrant(provider, grantedToTenants);
        var totalCapacity = provider.TotalCapacityBytes > 0 ? provider.TotalCapacityBytes : ProviderCapacity.DefaultCapacityBytes;
        var alreadyAllocated = grantedToTenants;

        return new StorageProviderAvailableQuotaDto
        {
            ProviderId = provider.Id,
            ProviderName = provider.Name,
            Type = provider.Type,
            TotalCapacityBytes = totalCapacity,
            CloudUsedBytes = provider.ExternalUsedBytes + provider.UsedCapacityBytes + provider.MigrationRetainedBytes,
            CloudFreeBytes = ProviderCapacity.RealFreeBytes(provider),
            AlreadyAllocatedBytes = alreadyAllocated,
            AvailableToAllocateBytes = availableToAllocate
        };
    }
}
