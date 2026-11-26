using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetOwnDepartmentRetentionPolicy;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetupDepartment;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentSetupInfo;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Department;

/// <summary>
/// Quản lý thiết lập ban đầu cho phòng ban do chính Trưởng phòng (Department Admin) thực hiện.
/// </summary>
[Route("api/department")]
public class DepartmentSetupController : ApiControllerBase
{
    /// <summary>
    /// Lấy thông tin khởi tạo phòng ban bao gồm Quota ví tạm mà TenantAdmin đã phân bổ cho Trưởng phòng.
    /// </summary>
    [Authorize(Policy = "department.manage")]
    [HttpGet("setup-info")]
    [ProducesResponseType(typeof(Result<DepartmentSetupInfoDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetSetupInfo()
    {
        var result = await Sender.Send(new GetDepartmentSetupInfoQuery());
        return HandleResult(result);
    }

    /// <summary>
    /// Trưởng phòng tự thiết lập thông tin phòng ban (Tên, Mã phòng, Thư mục gốc, Thời hạn lưu trữ) từ vùng nhớ Quota được cấp.
    /// </summary>
    /// <param name="request">Thông tin phòng ban cần thiết lập.</param>
    [Authorize(Policy = "department.manage")]
    [HttpPost("setup")]
    [ProducesResponseType(typeof(Result<DepartmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> SetupDepartment([FromBody] SetupDepartmentRequest request)
    {
        var command = new SetupDepartmentCommand
        {
            Name = request.Name,
            Code = request.Code,
            Description = request.Description,
            RetentionDays = request.RetentionDays > 0 ? request.RetentionDays : 30,
            AdminPersonalQuotaGB = request.AdminPersonalQuotaGB,
            AdminPersonalQuotaBytes = request.AdminPersonalQuotaBytes
        };

        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Trưởng phòng cập nhật thời hạn lưu trữ tệp tin mặc định cho phòng ban của mình.
    /// </summary>
    /// <param name="request">Thời hạn lưu trữ (ngày, > 0).</param>
    [Authorize(Policy = "department.manage")]
    [HttpPut("retention-policy")]
    [ProducesResponseType(typeof(Result<Guid>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> SetRetentionPolicy([FromBody] SetDepartmentRetentionPolicyRequest request)
    {
        var command = new SetOwnDepartmentRetentionPolicyCommand(request.RetentionDays);
        var result = await Sender.Send(command);
        return HandleResult(result);
    }
}

public record SetupDepartmentRequest(
    string Name,
    string Code,
    string? Description = null,
    int RetentionDays = 30,
    double? AdminPersonalQuotaGB = null,
    long? AdminPersonalQuotaBytes = null);

public record SetDepartmentRetentionPolicyRequest(int RetentionDays);
