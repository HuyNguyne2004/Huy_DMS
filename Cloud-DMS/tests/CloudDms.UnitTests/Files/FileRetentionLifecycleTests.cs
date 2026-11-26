using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetOwnDepartmentRetentionPolicy;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetupDepartment;
using CleanArchCqrs.Domain.Entities;
using Xunit;

namespace CloudDms.UnitTests.Files;

public sealed class FileRetentionLifecycleTests
{
    [Fact]
    public void FileEntry_ShouldHaveRetentionProperties()
    {
        var file = new FileEntry();

        var expiresAtProp = typeof(FileEntry).GetProperty("ExpiresAt");
        var warningSentProp = typeof(FileEntry).GetProperty("ExpiryWarningSentAt");

        Assert.NotNull(expiresAtProp);
        Assert.NotNull(warningSentProp);
        Assert.Equal(typeof(DateTimeOffset?), expiresAtProp.PropertyType);
        Assert.Equal(typeof(DateTimeOffset?), warningSentProp.PropertyType);

        Assert.Null(file.ExpiresAt);
        Assert.Null(file.ExpiryWarningSentAt);
    }

    [Fact]
    public void Department_ShouldHaveRetentionDaysDefaultingTo30()
    {
        var dept = new Department();

        var prop = typeof(Department).GetProperty("RetentionDays");
        Assert.NotNull(prop);
        Assert.Equal(typeof(int), prop.PropertyType);
        Assert.Equal(30, dept.RetentionDays);

        dept.RetentionDays = 90;
        Assert.Equal(90, dept.RetentionDays);

        Assert.Throws<ArgumentOutOfRangeException>(() => dept.RetentionDays = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => dept.RetentionDays = -5);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-10, false)]
    [InlineData(1, true)]
    [InlineData(30, true)]
    [InlineData(365, true)]
    public void SetOwnDepartmentRetentionPolicyCommandValidator_ValidatesPositiveDays(int days, bool expectedValid)
    {
        var validator = new SetOwnDepartmentRetentionPolicyCommandValidator();
        var command = new SetOwnDepartmentRetentionPolicyCommand(days);

        var result = validator.Validate(command);

        Assert.Equal(expectedValid, result.IsValid);
        if (!expectedValid)
        {
            Assert.Contains(result.Errors, e => e.PropertyName == nameof(SetOwnDepartmentRetentionPolicyCommand.RetentionDays));
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(15, true)]
    [InlineData(30, true)]
    public void SetupDepartmentCommandValidator_RetentionDaysMustBeGreaterThanZero(int days, bool expectedValid)
    {
        var validator = new SetupDepartmentCommandValidator();
        var command = new SetupDepartmentCommand
        {
            Name = "Phòng Kế Toán",
            Code = "DEPT_ACC",
            RetentionDays = days
        };

        var result = validator.Validate(command);

        Assert.Equal(expectedValid, result.IsValid);
        if (!expectedValid)
        {
            Assert.Contains(result.Errors, e => e.PropertyName == nameof(SetupDepartmentCommand.RetentionDays));
        }
    }
}
