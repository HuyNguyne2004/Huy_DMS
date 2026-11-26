using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Users.Queries.GetMe;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace CleanArchCqrs.Tests.Users;

public class GetMeQueryTests
{
    [Fact]
    public async Task ReturnsProfileAndPrimaryRole()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();

        var db = TestDbContextFactory.Create();

        var user = new User
        {
            Id = userId,
            TenantId = tenantId,
            DepartmentId = null,
            Email = "alice@example.com",
            FirstName = "Alice",
            LastName = "Smith",
            IsActive = true,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.UserId).Returns(userId);
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.Roles).Returns(new HashSet<string> { "Employee", "TenantAdmin" });
        currentUserMock.Setup(s => s.Permissions).Returns(new HashSet<string> { "file.read" });

        var handler = new GetMeQueryHandler(db, currentUserMock.Object);

        // Act
        var result = await handler.Handle(new GetMeQuery(), CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.Role.Should().Be("TenantAdmin");
        result.Roles.Should().HaveCount(2);
        result.Roles.Should().Contain("Employee");
        result.Roles.Should().Contain("TenantAdmin");
        result.Email.Should().Be("alice@example.com");
        result.FirstName.Should().Be("Alice");
        result.LastName.Should().Be("Smith");
        result.TenantId.Should().Be(tenantId);
    }
}
