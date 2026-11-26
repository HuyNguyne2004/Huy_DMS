using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Queries.GetDriveTrash;

public sealed record GetDriveTrashQuery(DriveKind Drive, Guid? DepartmentId) : IRequest<Result<IReadOnlyList<TrashItemDto>>>;
