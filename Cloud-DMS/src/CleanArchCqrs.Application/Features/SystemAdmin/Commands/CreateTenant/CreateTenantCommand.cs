using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenant;

/// <summary>
/// Tạo tenant mới kèm cấu hình Quota và tùy chọn mời Quản trị viên mới (TenantAdmin).
/// </summary>
public record CreateTenantCommand(
    string Name,
    string? StorageAllocated = null,
    string? Description = null,
    Guid? StorageProviderId = null,
    long? StorageQuotaBytes = null,
    string? AdminEmail = null,
    string? AdminFirstName = null,
    string? AdminLastName = null,
    string? AdminPhoneNumber = null) : IRequest<Result<TenantDto>>;

public class CreateTenantCommandHandler : IRequestHandler<CreateTenantCommand, Result<TenantDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly ISender _sender;

    public CreateTenantCommandHandler(
        IApplicationDbContext context,
        IQuotaAllocationService quotaAllocationService,
        ISender sender)
    {
        _context = context;
        _quotaAllocationService = quotaAllocationService;
        _sender = sender;
    }

    public async Task<Result<TenantDto>> Handle(CreateTenantCommand request, CancellationToken cancellationToken)
    {
        var name = (request.Name ?? string.Empty).Trim();
        if (name.Length is 0 or > 200)
            return Result<TenantDto>.Failure("Tên doanh nghiệp phải từ 1 đến 200 ký tự.");

        var code = await GenerateUniqueCodeAsync(name, cancellationToken);

        var tenant = new Tenant(Guid.NewGuid(), name, code, 0)
        {
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            IsActive = true
        };

        await _context.Tenants.AddAsync(tenant, cancellationToken);

        // 1. Phân bổ Quota
        var requestedBytes = request.StorageQuotaBytes ?? ParseStorageBytes(request.StorageAllocated);
        if (requestedBytes > 0)
        {
            if (request.StorageProviderId.HasValue)
            {
                await _quotaAllocationService.GrantAsync(
                    QuotaOwnerKind.Tenant, tenant.Id, requestedBytes, request.StorageProviderId.Value, cancellationToken);
            }
            else
            {
                var activeProviders = await _context.StorageProviders
                    .Where(p => p.IsActive)
                    .Select(p => p.Id)
                    .Take(2)
                    .ToListAsync(cancellationToken);

                if (activeProviders.Count == 1)
                {
                    await _quotaAllocationService.GrantAsync(
                        QuotaOwnerKind.Tenant, tenant.Id, requestedBytes, activeProviders[0], cancellationToken);
                }
            }
        }

        await _context.SaveChangesAsync(cancellationToken);

        // 2. Mời Quản trị viên Tenant (nếu được cung cấp)
        if (!string.IsNullOrWhiteSpace(request.AdminEmail))
        {
            try
            {
                await _sender.Send(new AssignVacantTenantAdminCommand(
                    TenantId: tenant.Id,
                    Email: request.AdminEmail.Trim(),
                    FirstName: request.AdminFirstName?.Trim() ?? string.Empty,
                    LastName: request.AdminLastName?.Trim() ?? string.Empty,
                    PhoneNumber: request.AdminPhoneNumber?.Trim()
                ), cancellationToken);
            }
            catch
            {
                // Giữ tenant đã tạo thành công; SystemAdmin có thể mời lại qua assign-admin
            }
        }

        return Result<TenantDto>.Success(new TenantDto
        {
            Id = tenant.Id,
            Name = tenant.Name,
            Code = tenant.Code,
            Description = tenant.Description,
            StorageQuotaBytes = tenant.StorageQuotaBytes,
            StorageUsedBytes = 0,
            IsActive = tenant.IsActive,
            QuotaRequestFeatureEnabled = tenant.QuotaRequestFeatureEnabled,
            UsersCount = 0,
            DepartmentsCount = 0,
            CreatedAt = tenant.CreatedAt,
            IsInterimManaged = false,
            AdminEmail = request.AdminEmail?.Trim(),
            AdminFullName = $"{request.AdminLastName} {request.AdminFirstName}".Trim(),
            AdminPhoneNumber = request.AdminPhoneNumber?.Trim(),
            HasPendingInvitation = !string.IsNullOrWhiteSpace(request.AdminEmail)
        });
    }

    private async Task<string> GenerateUniqueCodeAsync(string name, CancellationToken ct)
    {
        var letters = Regex.Replace(name, "[^A-Za-z0-9]", string.Empty).ToUpperInvariant();
        if (letters.Length == 0) letters = "TENANT";
        var baseCode = letters.Length > 8 ? letters[..8] : letters;

        if (!await _context.Tenants.AnyAsync(t => t.Code == baseCode, ct)) return baseCode;

        for (var suffix = 2; suffix <= 99; suffix++)
        {
            var tail = suffix.ToString();
            var candidate = (baseCode.Length + tail.Length > 8 ? baseCode[..(8 - tail.Length)] : baseCode) + tail;
            if (!await _context.Tenants.AnyAsync(t => t.Code == candidate, ct)) return candidate;
        }

        throw new InvalidOperationException("Không sinh được mã doanh nghiệp duy nhất.");
    }

    private static long ParseStorageBytes(string? value)
    {
        const long defaultBytes = 0L;
        if (string.IsNullOrWhiteSpace(value)) return defaultBytes;

        var match = Regex.Match(value.Trim(), @"^(?<n>\d+(?:[.,]\d+)?)\s*(?<u>TB|GB|MB|KB|B)?$", RegexOptions.IgnoreCase);
        if (!match.Success) return defaultBytes;
        if (!double.TryParse(match.Groups["n"].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var amount) || amount <= 0) return defaultBytes;

        var multiplier = match.Groups["u"].Value.ToUpperInvariant() switch
        {
            "TB" => 1024L * 1024 * 1024 * 1024,
            "MB" => 1024L * 1024,
            "KB" => 1024L,
            "B" => 1L,
            _ => 1024L * 1024 * 1024,
        };

        var bytes = amount * multiplier;
        return bytes >= long.MaxValue ? defaultBytes : (long)bytes;
    }
}
