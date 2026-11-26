using System.Data;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.GrantTenantStorageQuota;

/// <summary>
/// Cấp thêm quota cho Tenant trên một tài khoản lưu trữ cụ thể.
/// </summary>
public record GrantTenantStorageQuotaCommand(
    Guid TenantId,
    Guid StorageProviderId,
    long Bytes
) : IRequest<TenantStorageQuotaDto>;

public class GrantTenantStorageQuotaCommandHandler
    : IRequestHandler<GrantTenantStorageQuotaCommand, TenantStorageQuotaDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IExternalFolderService _externalFolderService;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IStorageProviderAlertMonitor? _alertMonitor;
    private readonly ILogger<GrantTenantStorageQuotaCommandHandler> _logger;

    public GrantTenantStorageQuotaCommandHandler(
        IApplicationDbContext context,
        IQuotaAllocationService quotaAllocationService,
        IExternalFolderService externalFolderService,
        IStorageServiceFactory storageServiceFactory,
        ILogger<GrantTenantStorageQuotaCommandHandler> logger)
        : this(context, quotaAllocationService, externalFolderService, storageServiceFactory, null, logger) {}

    public GrantTenantStorageQuotaCommandHandler(
        IApplicationDbContext context,
        IQuotaAllocationService quotaAllocationService,
        IExternalFolderService externalFolderService,
        IStorageServiceFactory storageServiceFactory,
        IStorageProviderAlertMonitor? alertMonitor = null,
        ILogger<GrantTenantStorageQuotaCommandHandler>? logger = null)
    {
        _context = context;
        _quotaAllocationService = quotaAllocationService;
        _externalFolderService = externalFolderService;
        _storageServiceFactory = storageServiceFactory;
        _alertMonitor = alertMonitor;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<GrantTenantStorageQuotaCommandHandler>.Instance;
    }

    public async Task<TenantStorageQuotaDto> Handle(
        GrantTenantStorageQuotaCommand request,
        CancellationToken cancellationToken)
    {
        var strategy = _context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

            var change = await _quotaAllocationService.GrantAsync(
                QuotaOwnerKind.Tenant,
                request.TenantId,
                request.Bytes,
                request.StorageProviderId,
                cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            // Task 8: đánh giá lại cảnh báo dung lượng sau khi cấp quota
            try { if (_alertMonitor != null) await _alertMonitor.ReevaluateAsync(request.StorageProviderId, cancellationToken); }
            catch (Exception ex) { _logger.LogWarning(ex, "ReevaluateAsync sau GrantTenant thất bại."); }

            // Task 5: EnsureFolderAsync for Tenant node best-effort after commit.
            try
            {
                var provider = await _context.StorageProviders
                    .FirstOrDefaultAsync(p => p.Id == request.StorageProviderId, cancellationToken);
                if (provider != null)
                {
                    var storage = _storageServiceFactory.CreateService(provider);
                    using var storageLease = storage as IDisposable;
                    await _externalFolderService.EnsureFolderAsync(provider, storage,
                        new StorageNode(ExternalFolderNodeKind.Tenant, request.TenantId), cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Best-effort EnsureFolderAsync for tenant {TenantId} failed after quota grant.", request.TenantId);
            }

            var tenant = await _context.Tenants
                .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken)
                ?? throw new KeyNotFoundException($"Không tìm thấy Tenant với ID {request.TenantId}");

            var allocations = await _context.QuotaAllocations
                .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == request.TenantId)
                .ToListAsync(cancellationToken);

            var totalAllocatedToDepts = await _context.Departments
                .Where(d => d.TenantId == request.TenantId)
                .SumAsync(d => d.QuotaBytes, cancellationToken);

            return new TenantStorageQuotaDto
            {
                TenantId = tenant.Id,
                TenantName = tenant.Name,
                TenantCode = tenant.Code,
                StorageProviderId = null,
                StorageProviderName = null,
                StorageProviderType = null,
                StorageQuotaBytes = tenant.StorageQuotaBytes,
                StorageUsedBytes = tenant.StorageUsedBytes,
                AllocatedToDepartmentsBytes = totalAllocatedToDepts,
                Allocations = allocations.Select(a => new TenantQuotaAllocationDto
                {
                    AllocationId = a.Id,
                    StorageProviderId = a.StorageProviderId,
                    GrantedBytes = a.GrantedBytes,
                    AllocatedToChildrenBytes = a.AllocatedToChildrenBytes,
                    UsedBytes = a.UsedBytes
                }).ToList()
            };
        });
    }
}
