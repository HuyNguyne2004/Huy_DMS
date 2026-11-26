using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CancelVacantTenantAdminInvitation;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenant;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.OffboardTenantAdmin;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ResendVacantTenantAdminInvitation;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetTenants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CleanArchCqrs.API.Controllers.Admin;

/// <summary>
/// Quản lý danh sách các Doanh nghiệp / Tổ chức (Tenants) trong toàn hệ thống.
/// Dành cho System Admin theo dõi và điều phối tài nguyên.
/// </summary>
[Authorize(Policy = "system.manage")]
[Route("api/admin/tenants")]
public class TenantsController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách tất cả các Doanh nghiệp (Tenants) trong hệ thống có phân trang và bộ lọc.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(Result<PaginatedList<TenantDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult> GetTenants([FromQuery] GetTenantsQuery query)
    {
        var result = await Sender.Send(query);
        return HandleResult(result);
    }

    /// <summary>
    /// Tạo Doanh nghiệp (Tenant) mới, phân bổ Quota và gửi thư mời kích hoạt Quản trị viên Doanh nghiệp (TenantAdmin).
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(Result<TenantDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> CreateTenant([FromBody] CreateTenantRequest request)
    {
        var command = new CreateTenantAdminCommand
        {
            TenantName = request.Name,
            Plan = request.StorageAllocated,
            Description = request.Description,
            StorageProviderId = request.StorageProviderId,
            StorageQuotaBytes = request.StorageQuotaBytes,
            Email = request.AdminEmail ?? string.Empty,
            FirstName = request.AdminFirstName ?? string.Empty,
            LastName = request.AdminLastName ?? string.Empty,
            PhoneNumber = request.AdminPhoneNumber
        };

        var result = await Sender.Send(command);
        if (!result.IsSuccess)
        {
            return BadRequest(result);
        }

        var user = result.Value!;
        var tenantDto = new TenantDto
        {
            Id = user.TenantId ?? Guid.Empty,
            Name = user.TenantName ?? request.Name,
            Code = user.TenantCode ?? string.Empty,
            Description = request.Description,
            StorageQuotaBytes = request.StorageQuotaBytes ?? 0,
            IsActive = true,
            AdminId = user.Id,
            AdminEmail = user.Email,
            AdminFullName = user.FullName,
            AdminPhoneNumber = user.PhoneNumber,
            HasPendingInvitation = true,
            CreatedAt = user.CreatedAt
        };

        return Ok(Result<TenantDto>.Success(tenantDto));
    }

    /// <summary>
    /// Vô hiệu hóa Quản trị viên Doanh nghiệp (TenantAdmin) và chuyển giao quyền quản trị.
    /// Kịch bản 1: System Admin tiếp quản lâm thời điều hành tổ chức.
    /// Kịch bản 2: Mời Quản trị viên mới qua Email (48h) hoặc tái bổ nhiệm từ tài khoản unassigned.
    /// Zero File Transfer By Design: Toàn bộ file và quota phòng ban được bảo toàn nguyên vẹn.
    /// </summary>
    [HttpPost("{tenantId:guid}/offboard-admin")]
    [ProducesResponseType(typeof(Result<OffboardTenantAdminResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> OffboardTenantAdmin(
        [FromRoute] Guid tenantId,
        [FromBody] OffboardTenantAdminRequest request)
    {
        var result = await Sender.Send(request.ToCommand(tenantId));
        return HandleResult(result);
    }

    /// <summary>
    /// Mời Quản trị viên Doanh nghiệp Mới (TenantAdmin) cho Tenant đang khuyết Admin / tiếp quản lâm thời.
    /// Zero Secret & Zero File Transfer: Sinh token an toàn 48h gửi Gmail mời kích hoạt.
    /// </summary>
    [HttpPost("{tenantId:guid}/assign-admin")]
    [ProducesResponseType(typeof(Result<AssignVacantTenantAdminResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> AssignVacantTenantAdmin(
        [FromRoute] Guid tenantId,
        [FromBody] AssignVacantTenantAdminRequest request)
    {
        var command = new AssignVacantTenantAdminCommand(
            TenantId: tenantId,
            Email: request.Email,
            FirstName: request.FirstName,
            LastName: request.LastName,
            PhoneNumber: request.PhoneNumber,
            Note: request.Note
        );

        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Gửi lại thư mời kích hoạt Quản trị viên mới cho Tenant đang khuyết Admin (Gia hạn token thêm 48h).
    /// </summary>
    [HttpPost("{tenantId:guid}/resend-admin-invitation")]
    [ProducesResponseType(typeof(Result<ResendVacantTenantAdminInvitationResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> ResendVacantTenantAdminInvitation(
        [FromRoute] Guid tenantId)
    {
        var command = new ResendVacantTenantAdminInvitationCommand(tenantId);
        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Hủy lời mời Quản trị viên mới đang chờ xử lý của Tenant.
    /// Tích hợp cơ chế Dọn dẹp Thông minh (Smart Cleanup): Xóa hẳn tài khoản nếu gửi nhầm người ngoài.
    /// </summary>
    [HttpPost("{tenantId:guid}/cancel-admin-invitation")]
    [ProducesResponseType(typeof(Result<CancelVacantTenantAdminInvitationResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> CancelVacantTenantAdminInvitation(
        [FromRoute] Guid tenantId)
    {
        var command = new CancelVacantTenantAdminInvitationCommand(tenantId);
        var result = await Sender.Send(command);
        return HandleResult(result);
    }
}

/// <summary>Body cho POST api/admin/tenants. Khớp CreateSystemTenantPayload của frontend</summary>
public record CreateTenantRequest(
    string Name,
    string? StorageAllocated = null,
    string? Description = null,
    Guid? StorageProviderId = null,
    long? StorageQuotaBytes = null,
    string? AdminEmail = null,
    string? AdminFirstName = null,
    string? AdminLastName = null,
    string? AdminPhoneNumber = null
);

public record OffboardTenantAdminRequest(
    Guid TenantAdminId,
    string? Scenario = null,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    Guid? ReassignedUserId = null,
    string? Reason = null)
{
    public OffboardTenantAdminCommand ToCommand(Guid tenantId) => new(
        TenantId: tenantId,
        TenantAdminId: TenantAdminId,
        ScenarioRaw: Scenario,
        NewAdminEmail: NewAdminEmail,
        NewAdminFirstName: NewAdminFirstName,
        NewAdminLastName: NewAdminLastName,
        NewAdminPhoneNumber: NewAdminPhoneNumber,
        ReassignedUserId: ReassignedUserId,
        Reason: Reason
    );
}

public record AssignVacantTenantAdminRequest(
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber = null,
    string? Note = null
);

