using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.PurgeFolder;

public sealed record PurgeFolderCommand(Guid FolderId) : IRequest<Result>;
