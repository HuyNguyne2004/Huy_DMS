using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;

/// <summary>
/// Token lời mời chỉ tồn tại trong email kích hoạt, nên khi email không gửi được thì tài khoản
/// vẫn tạo xong nhưng không thể kích hoạt. <paramref name="ActivationEmailSent"/> để admin biết
/// có cần gửi lại lời mời hay không, thay vì luôn được báo là đã gửi.
/// </summary>
public sealed record CreateEmployeeResultDto(UserDto User, bool ActivationEmailSent);
