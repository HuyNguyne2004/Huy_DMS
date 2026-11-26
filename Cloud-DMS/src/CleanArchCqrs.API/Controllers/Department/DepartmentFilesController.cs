using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentFiles;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Department;

/// <summary>
/// Quản lý danh sách tệp tin và dung lượng lưu trữ của Phòng ban bởi Trưởng phòng (Department Admin) hoặc Quản trị viên.
/// </summary>
[Route("api/department/{departmentId:guid}/files")]
public class DepartmentFilesController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách tệp tin và tổng kết dung lượng lưu trữ của phòng ban.
    /// </summary>
    [Authorize]
    [HttpGet]
    [ProducesResponseType(typeof(Result<DepartmentStorageSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetDepartmentFiles(
        [FromRoute] Guid departmentId,
        [FromQuery] Guid? folderId,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null)
    {
        var query = new GetDepartmentFilesQuery
        {
            DepartmentId = departmentId,
            FolderId = folderId,
            PageNumber = pageNumber,
            PageSize = pageSize,
            SearchTerm = searchTerm
        };

        var result = await Sender.Send(query);
        return HandleResult(result);
    }
}
