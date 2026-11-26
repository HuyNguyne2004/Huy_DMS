using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetOwnDepartmentRetentionPolicy;

public record SetOwnDepartmentRetentionPolicyCommand(int RetentionDays) : IRequest<Result<Guid>>;

