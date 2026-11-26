using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.MoveFile;

public sealed record MoveFileCommand(Guid FileId, Guid? TargetFolderId) : IRequest<Result<DriveFileDto>>;
