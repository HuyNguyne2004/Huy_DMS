using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.TrashFolder;

public sealed record TrashFolderCommand(Guid FolderId) : IRequest<Result>;
