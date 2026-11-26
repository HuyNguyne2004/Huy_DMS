namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.TransferEmployeeDepartment;

/// <summary>
/// Body của request POST /{userId}/transfer-department.
/// </summary>
public record TransferDepartmentRequest(Guid TargetDepartmentId);
