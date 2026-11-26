using CleanArchCqrs.Application.Common.Authorization;

namespace CloudDms.UnitTests.Authorization;

public sealed class RolePrecedenceTests
{
    [Fact]
    public void EmptySet_ReturnsNull()
    {
        var result = RolePrecedence.Primary(new HashSet<string>());
        Assert.Null(result);
    }

    [Fact]
    public void EmployeeAndTenantAdmin_ReturnsTenantAdmin()
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Employee", "TenantAdmin" };
        Assert.Equal("TenantAdmin", RolePrecedence.Primary(roles));
    }

    [Fact]
    public void DepartmentAdminAndSystemAdmin_ReturnsSystemAdmin()
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DepartmentAdmin", "SystemAdmin" };
        Assert.Equal("SystemAdmin", RolePrecedence.Primary(roles));
    }

    [Fact]
    public void AllKnownRoles_ReturnsSystemAdmin()
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Employee", "TenantAdmin", "DepartmentAdmin", "SystemAdmin" };
        Assert.Equal("SystemAdmin", RolePrecedence.Primary(roles));
    }

    [Fact]
    public void OnlyEmployee_ReturnsEmployee()
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Employee" };
        Assert.Equal("Employee", RolePrecedence.Primary(roles));
    }

    [Fact]
    public void UnknownRole_ReturnsIt()
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Auditor" };
        Assert.Equal("Auditor", RolePrecedence.Primary(roles));
    }

    [Fact]
    public void MultipleUnknownRoles_ReturnsFirstAlphabetically()
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Zebra", "Alpha" };
        Assert.Equal("Alpha", RolePrecedence.Primary(roles));
    }
}
