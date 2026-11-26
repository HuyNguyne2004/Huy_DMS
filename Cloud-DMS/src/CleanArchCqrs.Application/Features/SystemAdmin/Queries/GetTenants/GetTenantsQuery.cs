using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetTenants;

public record GetTenantsQuery(
    int PageNumber = 1,
    int PageSize = 10,
    string? SearchTerm = null,
    string? StatusFilter = null
) : IRequest<Result<PaginatedList<TenantDto>>>;

public class GetTenantsQueryHandler : IRequestHandler<GetTenantsQuery, Result<PaginatedList<TenantDto>>>
{
    private readonly IApplicationDbContext _context;

    public GetTenantsQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result<PaginatedList<TenantDto>>> Handle(GetTenantsQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Tenants
            .AsNoTracking()
            .Include(t => t.Users)
                .ThenInclude(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
            .Include(t => t.Departments)
            .AsQueryable();

        // 1. Tìm kiếm theo từ khóa (Tên doanh nghiệp, Mã tổ chức, Email/Tên admin)
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = $"%{request.SearchTerm.Trim()}%";
            query = query.Where(t =>
                EF.Functions.Like(t.Name, pattern) ||
                EF.Functions.Like(t.Code, pattern) ||
                (t.Description != null && EF.Functions.Like(t.Description, pattern)) ||
                t.Users.Any(u =>
                    (u.Email != null && EF.Functions.Like(u.Email, pattern)) ||
                    EF.Functions.Like(u.FirstName, pattern) ||
                    EF.Functions.Like(u.LastName, pattern)));
        }

        // 2. Lọc theo trạng thái
        if (!string.IsNullOrWhiteSpace(request.StatusFilter) && !string.Equals(request.StatusFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            var filter = request.StatusFilter.Trim();
            if (string.Equals(filter, "Interim", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(t => t.IsInterimManaged);
            }
            else if (string.Equals(filter, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(t => !t.IsInterimManaged && t.Users.Any(u =>
                    !u.EmailConfirmed &&
                    u.UserRoles.Any(ur => ur.Role.Name == "TenantAdmin" || ur.Role.Name == "TENANTADMIN")));
            }
            else if (string.Equals(filter, "Active", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(t => t.IsActive && !t.IsInterimManaged &&
                    !t.Users.Any(u => !u.EmailConfirmed && u.UserRoles.Any(ur => ur.Role.Name == "TenantAdmin" || ur.Role.Name == "TENANTADMIN")));
            }
            else if (string.Equals(filter, "Suspended", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(t => !t.IsActive);
            }
        }

        query = query.OrderByDescending(t => t.CreatedAt);

        var totalCount = await query.CountAsync(cancellationToken);
        var pageNumber = request.PageNumber <= 0 ? 1 : request.PageNumber;
        var pageSize = Math.Clamp(request.PageSize <= 0 ? 10 : request.PageSize, 1, 100);

        var tenants = await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var tenantIds = tenants.Select(t => t.Id).ToList();

        var allocations = await _context.QuotaAllocations
            .AsNoTracking()
            .Include(a => a.StorageProvider)
            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && tenantIds.Contains(a.OwnerId))
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(cancellationToken);

        var allocLookup = allocations
            .GroupBy(a => a.OwnerId)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault());

        var dtoList = tenants.Select(t =>
        {
            allocLookup.TryGetValue(t.Id, out var firstAlloc);

            var adminUser = t.Users?.FirstOrDefault(u =>
                u.IsActive && u.UserRoles != null && u.UserRoles.Any(ur => ur.Role != null &&
                    (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "TENANTADMIN")))
                ?? t.Users?.FirstOrDefault(u => u.UserRoles != null && u.UserRoles.Any(ur => ur.Role != null &&
                    (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "TENANTADMIN")))
                ?? t.Users?.FirstOrDefault(u => u.IsActive)
                ?? t.Users?.FirstOrDefault();

            var adminFullName = adminUser != null
                ? $"{adminUser.LastName} {adminUser.FirstName}".Trim()
                : null;

            var hasPending = t.Users?.Any(u =>
                !u.EmailConfirmed &&
                u.UserRoles != null &&
                u.UserRoles.Any(ur => ur.Role != null && (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "TENANTADMIN"))) ?? false;

            return new TenantDto
            {
                Id = t.Id,
                Name = t.Name,
                Code = t.Code,
                Description = t.Description,
                StorageQuotaBytes = t.StorageQuotaBytes,
                StorageUsedBytes = t.StorageUsedBytes,
                IsActive = t.IsActive,
                QuotaRequestFeatureEnabled = t.QuotaRequestFeatureEnabled,
                StorageProviderId = firstAlloc?.StorageProviderId,
                StorageProviderName = firstAlloc?.StorageProvider?.Name,
                StorageProviderType = firstAlloc?.StorageProvider?.Type,
                UsersCount = t.Users?.Count ?? 0,
                DepartmentsCount = t.Departments?.Count ?? 0,
                CreatedAt = t.CreatedAt,

                AdminId = adminUser?.Id,
                AdminEmail = adminUser?.Email,
                AdminFullName = string.IsNullOrWhiteSpace(adminFullName) ? null : adminFullName,
                AdminPhoneNumber = adminUser?.PhoneNumber,
                IsInterimManaged = t.IsInterimManaged,
                VacantAdminUserId = t.VacantAdminUserId,
                InterimManagedByUserId = t.InterimManagedByUserId,
                InterimStartedAt = t.InterimStartedAt,
                HasPendingInvitation = hasPending,
            };
        }).ToList();

        var paginatedResult = new PaginatedList<TenantDto>(dtoList, totalCount, pageNumber, pageSize);
        return Result<PaginatedList<TenantDto>>.Success(paginatedResult);
    }
}
