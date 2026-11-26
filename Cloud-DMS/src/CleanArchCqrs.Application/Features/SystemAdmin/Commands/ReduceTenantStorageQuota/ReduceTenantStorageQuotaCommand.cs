using System.Data;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReduceTenantStorageQuota;

/// <summary>
/// Bớt quota khỏi Tenant (LIFO: bớt từ phần mới nhất trước).
/// </summary>
public record ReduceTenantStorageQuotaCommand(
    Guid TenantId,
    long Bytes
) : IRequest<TenantStorageQuotaDto>;

public class ReduceTenantStorageQuotaCommandHandler
    : IRequestHandler<ReduceTenantStorageQuotaCommand, TenantStorageQuotaDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IStorageProviderAlertMonitor? _alertMonitor;
    private readonly IQuotaLockMonitor? _lockMonitor;
    private readonly ILogger<ReduceTenantStorageQuotaCommandHandler> _logger;

    public ReduceTenantStorageQuotaCommandHandler(
        IApplicationDbContext context,
        IQuotaAllocationService quotaAllocationService,
        IStorageProviderAlertMonitor? alertMonitor = null,
        IQuotaLockMonitor? lockMonitor = null,
        ILogger<ReduceTenantStorageQuotaCommandHandler>? logger = null)
    {
        _context = context;
        _quotaAllocationService = quotaAllocationService;
        _alertMonitor = alertMonitor;
        _lockMonitor = lockMonitor;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ReduceTenantStorageQuotaCommandHandler>.Instance;
    }

    public async Task<TenantStorageQuotaDto> Handle(
        ReduceTenantStorageQuotaCommand request,
        CancellationToken cancellationToken)
    {
        var strategy = _context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

            var change = await _quotaAllocationService.ReduceAsync(
                QuotaOwnerKind.Tenant,
                request.TenantId,
                request.Bytes,
                cancellationToken);

            // Ghi lại provider IDs trước khi SaveChanges (ChangeTracker còn dữ liệu)
            var touchedProviderIds = change.TouchedAllocationIds.Count > 0
                ? await _context.QuotaAllocations
                    .Where(a => change.TouchedAllocationIds.Contains(a.Id))
                    .Select(a => a.StorageProviderId)
                    .Distinct()
                    .ToListAsync(cancellationToken)
                : new List<Guid>();

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            // Task 11: kiểm tra khoá/mở khoá sau khi bớt quota tenant
            if (_lockMonitor != null) await _lockMonitor.ReevaluateAsync(new LockReevaluation(
                request.TenantId,
                null,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.Tenant, request.TenantId) },
                true), cancellationToken);

            // Task 8: đánh giá lại cảnh báo dung lượng sau khi bớt quota
            foreach (var providerId in touchedProviderIds)
            {
                try { if (_alertMonitor != null) await _alertMonitor.ReevaluateAsync(providerId, cancellationToken); }
                catch (Exception ex) { _logger.LogWarning(ex, "ReevaluateAsync sau ReduceTenant thất bại cho provider {ProviderId}.", providerId); }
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
