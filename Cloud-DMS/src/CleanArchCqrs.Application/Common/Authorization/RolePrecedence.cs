namespace CleanArchCqrs.Application.Common.Authorization;

public static class RolePrecedence
{
    private static readonly string[] KnownOrder =
    [
        "SystemAdmin",
        "TenantAdmin",
        "DepartmentAdmin",
        "Employee"
    ];

    /// <summary>
    /// Returns the highest-precedence role from the set, or null if the set is empty.
    /// Order: SystemAdmin > TenantAdmin > DepartmentAdmin > Employee, then unknown roles alphabetically.
    /// </summary>
    public static string? Primary(IReadOnlySet<string> roles)
    {
        if (roles.Count == 0) return null;

        foreach (var known in KnownOrder)
        {
            if (roles.Contains(known, StringComparer.OrdinalIgnoreCase))
                return known;
        }

        // Unknown roles, alphabetical
        return roles.OrderBy(r => r, StringComparer.Ordinal).First();
    }
}
