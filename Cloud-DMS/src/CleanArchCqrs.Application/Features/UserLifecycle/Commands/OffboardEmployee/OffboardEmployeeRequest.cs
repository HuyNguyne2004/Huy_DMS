using System;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

/// <summary>
/// DTO nhận yêu cầu từ API Controller khi thực hiện vô hiệu hóa nhân viên.
/// </summary>
public record OffboardEmployeeRequest(
    Guid EmployeeId,
    Guid? TargetUserId = null,
    string? NewEmployeeEmail = null,
    string? NewEmployeeFirstName = null,
    string? NewEmployeeLastName = null,
    string? NewEmployeePhoneNumber = null,
    string? HandoverReason = null
);

