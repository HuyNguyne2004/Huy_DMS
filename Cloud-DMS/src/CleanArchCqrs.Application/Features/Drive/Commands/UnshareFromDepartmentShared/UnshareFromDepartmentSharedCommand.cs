using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.UnshareFromDepartmentShared;

public sealed record UnshareFromDepartmentSharedCommand(Guid FileId) : IRequest<Result>;
