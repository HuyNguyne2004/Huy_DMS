using CleanArchCqrs.Domain.Entities;
using System;

namespace CleanArchCqrs.Application.Features.SystemAdmin.DTOs;

public class TenantDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? Description { get; set; }
    public long StorageQuotaBytes { get; set; }
    public long StorageUsedBytes { get; set; }
    public bool IsActive { get; set; }
    public bool QuotaRequestFeatureEnabled { get; set; }
    public Guid? StorageProviderId { get; set; }
    public string? StorageProviderName { get; set; }
    public StorageProviderType? StorageProviderType { get; set; }
    public int UsersCount { get; set; }
    public int DepartmentsCount { get; set; }
    public DateTime CreatedAt { get; set; }

    // Thông tin Quản trị viên (TenantAdmin) & Tiếp quản lâm thời
    public Guid? AdminId { get; set; }
    public string? AdminEmail { get; set; }
    public string? AdminFullName { get; set; }
    public string? AdminPhoneNumber { get; set; }
    public bool IsInterimManaged { get; set; }
    public Guid? VacantAdminUserId { get; set; }
    public Guid? InterimManagedByUserId { get; set; }
    public DateTime? InterimStartedAt { get; set; }
    public bool HasPendingInvitation { get; set; }
}
