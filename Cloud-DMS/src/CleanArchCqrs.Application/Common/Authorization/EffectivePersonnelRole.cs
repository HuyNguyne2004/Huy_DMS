namespace CleanArchCqrs.Application.Common.Authorization;
public static class EffectivePersonnelRole
{
    public static string Name(string role) => role is "Employee" or "Manager" ? "User" : role;
}
