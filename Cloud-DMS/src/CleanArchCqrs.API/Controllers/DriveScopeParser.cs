using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.API.Controllers;

/// <summary>
/// Parses a drive-scope string from a form or query parameter into a <see cref="DriveKind"/>.
/// </summary>
public static class DriveScopeParser
{
    /// <summary>
    /// Parses <paramref name="value"/> into <paramref name="kind"/>.
    /// <list type="bullet">
    ///   <item>null or empty → <see cref="DriveKind.Personal"/> (returns true)</item>
    ///   <item>"personal" (case-insensitive) → <see cref="DriveKind.Personal"/> (returns true)</item>
    ///   <item>"shared", "department" (case-insensitive) → <see cref="DriveKind.DepartmentShared"/> (returns true)</item>
    ///   <item>any other value → false</item>
    /// </list>
    /// </summary>
    public static bool TryParse(string? value, out DriveKind kind)
    {
        if (string.IsNullOrEmpty(value) ||
            string.Equals(value, "personal", StringComparison.OrdinalIgnoreCase))
        {
            kind = DriveKind.Personal;
            return true;
        }

        if (string.Equals(value, "shared", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "department", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "department-shared", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "departmentshared", StringComparison.OrdinalIgnoreCase))
        {
            kind = DriveKind.DepartmentShared;
            return true;
        }

        kind = default;
        return false;
    }
}
