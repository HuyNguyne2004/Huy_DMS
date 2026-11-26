using CleanArchCqrs.API.Controllers;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Tests.Files;

public class UploadScopeContractTests
{
    [Fact]
    public async Task RootUploadContractsForwardSharedDriveAndDepartment()
    {
        var department = Guid.NewGuid();
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<UploadFileCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<FileEntryDto>.Failure("test"));
        sender.Setup(s => s.Send(It.IsAny<UploadArchiveCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<FileEntryDto>.Failure("test"));
        sender.Setup(s => s.Send(It.IsAny<BeginMultipartUploadCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartUploadSessionDto(Guid.NewGuid(), Guid.NewGuid(), 1,
                DateTimeOffset.UtcNow.AddMinutes(5), 1));
        using var services = new ServiceCollection().AddSingleton(sender.Object).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var files = new FilesController { ControllerContext = new() { HttpContext = http } };
        using var body = new MemoryStream(new byte[] { 1 });
        var input = new List<IFormFile> { new FormFile(body, 0, 1, "files", "a.txt")
            { Headers = new HeaderDictionary(), ContentType = "text/plain" } };
        await files.Upload(input, null, "shared", department);
        sender.Verify(s => s.Send(It.Is<UploadArchiveCommand>(c => c.Drive == DriveKind.DepartmentShared
            && c.DepartmentId == department && c.FolderId == null && c.Transparent), It.IsAny<CancellationToken>()), Times.Once);
        await files.BeginMultipart(new("a.txt", 1, null, null, "shared", department), "scope-test");
        sender.Verify(s => s.Send(It.Is<BeginMultipartUploadCommand>(c => c.Drive == DriveKind.DepartmentShared
            && c.DepartmentId == department && c.IdempotencyKey == "scope-test"), It.IsAny<CancellationToken>()), Times.Once);
        input.Add(new FormFile(body, 0, 1, "files", "b.txt"));
        await files.Upload(input, null, "shared", department);
        var archives = new ArchiveTransfersController(sender.Object);
        await archives.Upload(input, ["a.txt", "b.txt"], "test.zip", null, drive: "shared", departmentId: department);
        sender.Verify(s => s.Send(It.Is<UploadArchiveCommand>(c => c.Drive == DriveKind.DepartmentShared
            && c.DepartmentId == department && c.FolderId == null), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task InvalidDriveIsRejectedBeforeDispatch()
    {
        var sender = new Mock<ISender>(MockBehavior.Strict);
        var controller = new FilesController();
        Assert.IsType<BadRequestObjectResult>(await controller.Upload([], null, "invalid"));
        Assert.IsType<BadRequestObjectResult>((await controller.BeginMultipart(new("a.txt", 1, null, null, "invalid"))).Result);
        Assert.IsType<BadRequestObjectResult>(await new ArchiveTransfersController(sender.Object)
            .Upload([], [], "test.zip", null, drive: "invalid"));
    }
}
