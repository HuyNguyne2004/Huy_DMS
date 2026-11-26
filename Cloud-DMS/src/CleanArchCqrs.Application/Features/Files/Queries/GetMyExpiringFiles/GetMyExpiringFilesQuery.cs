using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetMyExpiringFiles;

public record GetMyExpiringFilesQuery(
    int Days = 7,
    int PageNumber = 1,
    int PageSize = 20
) : IRequest<Result<ExpiringFilesSummaryDto>>;

