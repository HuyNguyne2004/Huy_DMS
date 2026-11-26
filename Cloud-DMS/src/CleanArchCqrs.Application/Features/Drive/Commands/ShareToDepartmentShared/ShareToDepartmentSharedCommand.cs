using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.ShareToDepartmentShared;

public sealed record ShareToDepartmentSharedCommand(Guid FileId, Guid? TargetFolderId)
    : IRequest<Result<DepartmentSharedLinkDto>>;

public sealed record DepartmentSharedLinkDto(Guid FileId, Guid DepartmentId, Guid? TargetFolderId);
