using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Queries.GetDriveChildren;

public sealed record GetDriveChildrenQuery(
    DriveKind Drive,
    Guid? DepartmentId,
    Guid? FolderId) : IRequest<Result<DriveChildrenDto>>;
