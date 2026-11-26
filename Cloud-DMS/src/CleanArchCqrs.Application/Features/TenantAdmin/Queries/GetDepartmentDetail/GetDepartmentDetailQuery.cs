using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentDetail;

public sealed record GetDepartmentDetailQuery(Guid TenantId, Guid DepartmentId)
    : IRequest<Result<DepartmentDetailDto>>;
