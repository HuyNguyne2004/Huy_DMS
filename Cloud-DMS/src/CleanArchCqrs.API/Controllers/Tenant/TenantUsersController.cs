using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantUsers;
using CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;
using CleanArchCqrs.Application.Features.UserLifecycle.Commands.TransferEmployeeDepartment;
using CleanArchCqrs.Application.Features.UserLifecycle.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Tenant;

/// <summary>
/// Tenant Users Query Controller.
/// Cung cấp truy vấn danh sách người dùng trong phạm vi Tenant dành cho Tenant Admin / Department Admin.
/// </summary>
[Route("api/tenant/{tenantId:guid}/users")]
public class TenantUsersController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách người dùng thuộc Tenant (có phân trang và lọc theo phòng ban / tìm kiếm).
    /// </summary>
    [Authorize(Policy = "user.read")]
    [HttpGet]
    [HttpGet("/api/tenants/{tenantId:guid}/users")]
    [ProducesResponseType(typeof(Result<PaginatedList<UserDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetTenantUsers(
        [FromRoute] Guid tenantId,
        [FromQuery] string? searchTerm = null,
        [FromQuery] Guid? roleId = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 50)
    {
        var query = new GetTenantUsersWithPaginationQuery
        {
            TenantId = tenantId,
            SearchTerm = searchTerm,
            RoleId = roleId,
            DepartmentId = departmentId,
            IsActive = isActive,
            PageNumber = pageNumber,
            PageSize = pageSize
        };

        var result = await Sender.Send(query);
        return HandleResult(result);
    }
/// <summary>
    /// Vô hiệu hóa tài khoản Nhân viên cấp Tenant và bàn giao dữ liệu về Kho chung phòng ban (Chế độ Chỉ đọc).
    /// </summary>
    [Authorize(Policy = "user.manage")]
    [HttpPost("employees/offboard")]
    [HttpPost("/api/tenant/{tenantId:guid}/employees/offboard")]
    [ProducesResponseType(typeof(Result<OffboardEmployeeResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> OffboardEmployee(
        [FromRoute] Guid tenantId,
        [FromBody] OffboardEmployeeRequest request)
    {
        var command = new OffboardEmployeeCommand(
            TenantId: tenantId,
            EmployeeId: request.EmployeeId,
            TargetUserId: request.TargetUserId,
            NewEmployeeEmail: request.NewEmployeeEmail,
            NewEmployeeFirstName: request.NewEmployeeFirstName,
            NewEmployeeLastName: request.NewEmployeeLastName,
            NewEmployeePhoneNumber: request.NewEmployeePhoneNumber,
            HandoverReason: request.HandoverReason
        );

        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Đổi phòng ban cho nhân viên, kèm bàn giao tệp liên kết Kho chung về phòng ban cũ.
    /// </summary>
    [Authorize(Policy = "user.manage")]
    [HttpPost("{userId:guid}/transfer-department")]
    [ProducesResponseType(typeof(Result<EmployeeDepartmentTransferResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> TransferEmployeeDepartment(
        [FromRoute] Guid tenantId,
        [FromRoute] Guid userId,
        [FromBody] TransferDepartmentRequest request)
    {
        var command = new TransferEmployeeDepartmentCommand(
            TenantId: tenantId,
            UserId: userId,
            TargetDepartmentId: request.TargetDepartmentId);

        var result = await Sender.Send(command);
        return HandleResult(result);
    }
}
