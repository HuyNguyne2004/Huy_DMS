using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.RenameFile;

public sealed record RenameFileCommand(Guid FileId, string Name) : IRequest<Result<DriveFileDto>>;
