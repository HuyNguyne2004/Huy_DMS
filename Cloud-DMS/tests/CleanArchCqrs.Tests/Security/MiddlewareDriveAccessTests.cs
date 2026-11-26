using CleanArchCqrs.API.Middleware;
using CleanArchCqrs.Application.Features.Drive.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

namespace CleanArchCqrs.Tests.Security;

/// <summary>
/// Verifies that GlobalExceptionHandlerMiddleware maps DriveAccessDeniedException to HTTP 403
/// and passes the raw exception message through to the response body.
/// </summary>
public class MiddlewareDriveAccessTests
{
    [Fact]
    public async Task Middleware_DriveAccessDenied_Returns403WithMessage()
    {
        const string DeniedMessage = "Bạn không có quyền truy cập Drive này.";

        // Arrange: pipeline throws DriveAccessDeniedException
        var middleware = new GlobalExceptionHandlerMiddleware(
            _ => throw new DriveAccessDeniedException(DeniedMessage),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new System.IO.MemoryStream();

        // Act
        await middleware.InvokeAsync(httpContext);

        // Assert status code
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // Assert response body contains the message
        httpContext.Response.Body.Seek(0, System.IO.SeekOrigin.Begin);
        using var doc = await JsonDocument.ParseAsync(httpContext.Response.Body);
        var detail = doc.RootElement.GetProperty("detail").GetString();
        detail.Should().Be(DeniedMessage);
    }
}
