namespace CloudDms.UnitTests.Authorization;

using System;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Xunit;

public class DelegationAssignmentTests
{
    [Fact]
    public void IsActive_WhenWithinTimeWindowAndActiveStatus_ShouldReturnTrue()
    {
        var now = DateTimeOffset.UtcNow;
        var assignment = new DelegationAssignment
        {
            Status = DelegationStatus.Active,
            StartsAt = now.AddMinutes(-5),
            ExpiresAt = now.AddMinutes(30)
        };

        Assert.True(assignment.IsEffectiveAt(now));
    }

    [Fact]
    public void IsActive_WhenExpiredTimeWindow_ShouldReturnFalse()
    {
        var now = DateTimeOffset.UtcNow;
        var assignment = new DelegationAssignment
        {
            Status = DelegationStatus.Active,
            StartsAt = now.AddHours(-2),
            ExpiresAt = now.AddMinutes(-1)
        };

        Assert.False(assignment.IsEffectiveAt(now));
    }

    [Fact]
    public void IsActive_WhenRevoked_ShouldReturnFalse()
    {
        var now = DateTimeOffset.UtcNow;
        var assignment = new DelegationAssignment
        {
            Status = DelegationStatus.Revoked,
            StartsAt = now.AddMinutes(-10),
            ExpiresAt = now.AddMinutes(10)
        };

        Assert.False(assignment.IsEffectiveAt(now));
    }
}
