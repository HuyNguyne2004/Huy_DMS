using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetExpiringFiles;

public record GetExpiringFilesQuery(
    int Days = 7,
    int PageNumber = 1,
    int PageSize = 20,
    Guid? DepartmentId = null
) : IRequest<Result<ExpiringFilesSummaryDto>>;
