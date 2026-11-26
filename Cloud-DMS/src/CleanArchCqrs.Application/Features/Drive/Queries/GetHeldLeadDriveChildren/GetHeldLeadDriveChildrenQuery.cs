using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Queries.GetHeldLeadDriveChildren;

public sealed record GetHeldLeadDriveChildrenQuery(Guid DepartmentId, Guid? FolderId) : IRequest<Result<DriveChildrenDto>>;
