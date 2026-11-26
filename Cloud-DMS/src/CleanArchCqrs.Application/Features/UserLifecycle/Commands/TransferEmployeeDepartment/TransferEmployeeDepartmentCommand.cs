using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.UserLifecycle.Services;
using MediatR;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.TransferEmployeeDepartment;

/// <summary>
/// Lệnh đổi phòng cho nhân viên, kèm bàn giao tệp liên kết Kho chung về phòng cũ.
/// </summary>
public sealed record TransferEmployeeDepartmentCommand(
    Guid TenantId,
    Guid UserId,
    Guid TargetDepartmentId) : IRequest<Result<EmployeeDepartmentTransferResult>>;
