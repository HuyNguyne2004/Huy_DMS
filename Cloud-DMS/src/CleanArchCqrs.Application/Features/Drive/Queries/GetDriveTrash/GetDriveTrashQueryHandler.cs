using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Queries.GetDriveTrash;

public sealed class GetDriveTrashQueryHandler(
    IDriveAccessService driveAccessService,
    IDriveTrashService trashService) : IRequestHandler<GetDriveTrashQuery, Result<IReadOnlyList<TrashItemDto>>>
{
    public async Task<Result<IReadOnlyList<TrashItemDto>>> Handle(GetDriveTrashQuery request, CancellationToken cancellationToken)
    {
        try
        {
            var drive = await driveAccessService.ResolveAsync(request.Drive, request.DepartmentId, cancellationToken);
            var items = await trashService.ListAsync(drive.Kind, drive.OwnerId, DateTime.UtcNow, cancellationToken);
            return Result.Success(items);
        }
        catch (DriveAccessDeniedException)
        {
            throw;
        }
        catch (BusinessRuleException ex)
        {
            return Result.Failure<IReadOnlyList<TrashItemDto>>(ex.Message);
        }
        catch
        {
            return Result.Failure<IReadOnlyList<TrashItemDto>>("Đã xảy ra lỗi, vui lòng thử lại.");
        }
    }
}
