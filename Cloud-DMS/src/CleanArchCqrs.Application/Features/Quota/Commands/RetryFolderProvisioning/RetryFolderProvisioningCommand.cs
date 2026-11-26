using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Commands.RetryFolderProvisioning;

/// <summary>
/// T-35: admin thử lại thủ công việc tạo folder Drive/OneDrive cho một tài khoản (đồng bộ, trả kết quả ngay).
/// </summary>
public record RetryFolderProvisioningCommand(Guid UserId) : IRequest<Result<FolderProvisioningResultDto>>;

public record FolderProvisioningResultDto(Guid UserId, string Outcome, string ProvisioningState);
