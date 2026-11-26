using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.EmptyTrash;

public sealed record EmptyTrashCommand(DriveKind Drive, Guid? DepartmentId) : IRequest<Result>;
