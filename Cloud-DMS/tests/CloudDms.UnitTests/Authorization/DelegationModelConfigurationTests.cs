namespace CloudDms.UnitTests.Authorization;

using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

public class DelegationModelConfigurationTests
{
    [Fact]
    public void IApplicationDbContext_ShouldExposeDelegationAssignmentsDbSet()
    {
        var property = typeof(IApplicationDbContext).GetProperty(nameof(IApplicationDbContext.DelegationAssignments));
        Assert.NotNull(property);
        Assert.Equal(typeof(DbSet<DelegationAssignment>), property.PropertyType);
    }
}
