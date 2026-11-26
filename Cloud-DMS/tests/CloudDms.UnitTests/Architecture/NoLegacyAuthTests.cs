using System.Reflection;
using CleanArchCqrs.Domain.Entities;
using Xunit;

namespace CloudDms.UnitTests.Architecture;

public sealed class NoLegacyAuthTests
{
    private static Assembly InfrastructureAssembly =>
        typeof(CleanArchCqrs.Infrastructure.Persistence.AppDbContext).Assembly;

    private static Assembly ApplicationAssembly =>
        typeof(CleanArchCqrs.Application.Common.Authorization.RolePrecedence).Assembly;

    [Fact]
    public void NoHs256OrJwtIssuanceInDms()
    {
        // JwtTokenService must not exist in any DMS assembly
        var allTypes = InfrastructureAssembly.GetTypes()
            .Concat(ApplicationAssembly.GetTypes());

        var jwtServiceType = allTypes.FirstOrDefault(t => t.Name == "JwtTokenService");
        Assert.Null(jwtServiceType);

        // No reference to System.IdentityModel.Tokens.Jwt (JWT issuance) in Infrastructure
        var infraReferencedAssemblies = InfrastructureAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        Assert.DoesNotContain("System.IdentityModel.Tokens.Jwt", infraReferencedAssemblies);
    }

    [Fact]
    public void UserEntityHasNoCredentialProperties()
    {
        var userType = typeof(User);

        Assert.Null(userType.GetProperty("PasswordHash"));
        Assert.Null(userType.GetProperty("GoogleSubject"));
        Assert.Null(userType.GetProperty("GoogleIssuer"));
    }
}
