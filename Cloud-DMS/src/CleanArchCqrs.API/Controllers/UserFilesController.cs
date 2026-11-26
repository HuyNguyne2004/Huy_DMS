using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Users.DTOs;
using CleanArchCqrs.Application.Features.Users.Queries.GetMyFiles;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

/// <summary>
/// Controller xử lý các tác vụ quản lý tệp tin của người dùng cá nhân (My Drive).
/// </summary>
[Authorize]
[ApiController]
[Route("api/users")]
public class UserFilesController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách tệp tin cá nhân của người dùng hiện tại (bao gồm tệp do mình tải lên và tệp được chia sẻ).
    /// </summary>
    [HttpGet("me/files")]
    [ProducesResponseType(typeof(Result<MyFilesResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetMyFiles(
        [FromQuery] Guid? folderId = null,
        [FromQuery] string? filter = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 50)
    {
        var query = new GetMyFilesQuery
        {
            FolderId = folderId,
            Filter = filter,
            SearchTerm = searchTerm,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
        var result = await Sender.Send(query);
        return HandleResult(result);
    }
}
