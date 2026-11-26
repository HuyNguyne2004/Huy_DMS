using System;
using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

/// <summary>
/// Command vô hiệu hóa tài khoản nhân viên (Employee), thu hồi token tức thì,
/// chuyển giao toàn bộ tài sản số về Kho chung phòng ban (DepartmentShared) trong Thư mục Bàn giao Chỉ đọc,
/// và thu hồi 100% Quota cá nhân hoàn trả về Quỹ phòng ban.
/// </summary>
public record OffboardEmployeeCommand(
    Guid TenantId,
    Guid EmployeeId,
    Guid? TargetUserId = null,
    string? NewEmployeeEmail = null,
    string? NewEmployeeFirstName = null,
    string? NewEmployeeLastName = null,
    string? NewEmployeePhoneNumber = null,
    string? HandoverReason = null
) : IRequest<Result<OffboardEmployeeResultDto>>;

