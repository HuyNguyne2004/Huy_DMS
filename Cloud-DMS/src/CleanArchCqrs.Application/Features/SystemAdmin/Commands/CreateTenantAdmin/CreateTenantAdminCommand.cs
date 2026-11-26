using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using MediatR;
using System;
using System.Collections.Generic;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;

/// <summary>
/// Khởi tạo Tổ chức (Tenant) và Quản trị viên Doanh nghiệp (TenantAdmin) mới.
/// Tự động gán quyền, phân bổ Quota, phát hành token lời mời 48h, gửi email kích hoạt và tạo thư mục gốc trên Storage Provider.
/// </summary>
public record CreateTenantAdminCommand : IRequest<Result<UserDto>>
{
    public string Email { get; init; } = string.Empty;
    public string? Password { get; init; }
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string? PhoneNumber { get; init; }
    public string? TenantName { get; init; }
    public string? Plan { get; init; }
    public string? Description { get; init; }
    public List<Guid> RoleIds { get; init; } = new();
    public Guid? TenantId { get; init; }
    public Guid? StorageProviderId { get; init; }
    public long? StorageQuotaBytes { get; init; }
}
