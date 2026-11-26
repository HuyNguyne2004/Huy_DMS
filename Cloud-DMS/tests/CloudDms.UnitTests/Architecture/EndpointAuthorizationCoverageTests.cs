using System.Reflection;
using CleanArchCqrs.API.Authorization;
using CleanArchCqrs.Application.Common.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CloudDms.UnitTests.Architecture;

/// <summary>
/// Verifies that every controller action is either authenticated or explicitly
/// allowlisted as anonymous, and that the SystemAdmin seed covers every policy name.
/// </summary>
public sealed class EndpointAuthorizationCoverageTests
{
    // Expected breakdown of AnonymousAllowlist:
    //   1 x FilesController.DownloadFile (ticket-based download)
    //
    // DMS KHONG con endpoint auth nao. Toan bo CleanArchCqrs.API/Controllers/AuthController da
    // bi xoa: no la scaffolding dev voi login KHONG kiem mat khau (LoginRequest.Password khong
    // he duoc doc), refresh phat token cho mot Guid ngau nhien, va GenerateDevJwt ky bang 32
    // byte ngau nhien. Khong gi tham chieu toi no, va Kong dua /api/auth ve Auth Service.
    // Dinh danh thuc nam o CloudDms.Auth.API/Controllers/{AuthController,GoogleAuthController}:
    // api/auth/{csrf,login,refresh,logout} va api/auth/google/{start,callback,status}.
    // Them lai bat ky endpoint auth nao vao DMS la mot sai lam kien truc, khong phai mot entry
    // can allowlist.
    // Update ExpectedAllowlistCount when adding/removing entries.
    private const int ExpectedAllowlistCount = 1;

    private static readonly HashSet<string> AnonymousAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        // Spec item 1: ticket-based proxied file download
        "FilesController.DownloadFile",
        // Health-check endpoints are ASP.NET middleware - they don't appear in controller reflection.
    };

    private static Assembly ApiAssembly =>
        typeof(CleanArchCqrs.API.Controllers.FilesController).Assembly;

    private static IEnumerable<(Type Controller, MethodInfo Action)> GetAllControllerActions()
    {
        return ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t)
                        && !t.IsAbstract
                        && t.GetCustomAttribute<ApiControllerAttribute>() != null)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpGetAttribute>().Any()
                            || m.GetCustomAttributes<HttpPostAttribute>().Any()
                            || m.GetCustomAttributes<HttpPutAttribute>().Any()
                            || m.GetCustomAttributes<HttpDeleteAttribute>().Any()
                            || m.GetCustomAttributes<HttpPatchAttribute>().Any())
                .Select(m => (t, m)));
    }

    [Fact]
    public void AllowlistSizeMatchesExpected()
    {
        Assert.Equal(ExpectedAllowlistCount, AnonymousAllowlist.Count);
    }

    [Fact]
    public void EveryActionIsProtectedOrAllowlisted()
    {
        var violations = new List<string>();

        foreach (var (controller, action) in GetAllControllerActions())
        {
            var controllerKey = $"{controller.Name}.{action.Name}";

            var hasAllowAnonymous =
                action.GetCustomAttributes<AllowAnonymousAttribute>().Any() ||
                controller.GetCustomAttributes<AllowAnonymousAttribute>().Any();

            if (hasAllowAnonymous)
            {
                // [AllowAnonymous] is only permitted for explicitly allowlisted items
                if (!AnonymousAllowlist.Contains(controllerKey))
                {
                    violations.Add($"[AllowAnonymous] not in allowlist: {controllerKey}");
                }
                continue;
            }

            // Action must have [Authorize] at action or controller level
            var hasAuthorize =
                action.GetCustomAttributes<AuthorizeAttribute>().Any() ||
                controller.GetCustomAttributes<AuthorizeAttribute>().Any();

            if (!hasAuthorize)
            {
                violations.Add($"No [Authorize] and not in allowlist: {controllerKey}");
            }
        }

        Assert.True(violations.Count == 0,
            "Authorization coverage failures:\n" + string.Join("\n", violations));
    }

    [Fact]
    public void SystemAdminSeedCoversEveryPolicy()
    {
        // Gather all policy names used in [Authorize(Policy=...)] across all controllers
        var policyNames = GetAllControllerActions()
            .SelectMany(x =>
            {
                var fromAction = x.Action.GetCustomAttributes<AuthorizeAttribute>()
                    .Where(a => !string.IsNullOrEmpty(a.Policy))
                    .Select(a => a.Policy!);
                var fromController = x.Controller.GetCustomAttributes<AuthorizeAttribute>()
                    .Where(a => !string.IsNullOrEmpty(a.Policy))
                    .Select(a => a.Policy!);
                return fromAction.Concat(fromController);
            })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Gather all permission names from the PermissionNames constants class
        var seedPermissions = typeof(PermissionNames)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && !f.IsInitOnly && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = policyNames.Except(seedPermissions).ToList();

        Assert.True(missing.Count == 0,
            "Policy names used in controllers but missing from PermissionNames (SystemAdmin seed):\n"
            + string.Join("\n", missing));
    }

    [Fact]
    public async Task PolicyProvider_DoesNotBypassForSystemAdminRole()
    {
        // A principal with role "SystemAdmin" but WITHOUT the specific permission claim
        // should FAIL the policy assertion, now that the SystemAdmin bypass is removed.

        var options = Options.Create(new AuthorizationOptions());
        var provider = new PermissionPolicyProvider(options);

        const string policyName = "file.read";
        var policy = await provider.GetPolicyAsync(policyName);
        Assert.NotNull(policy);

        // Build a principal that has the SystemAdmin role but NOT the permission claim
        var identity = new System.Security.Claims.ClaimsIdentity(
            new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, "SystemAdmin"),
                new System.Security.Claims.Claim("role", "SystemAdmin"),
            },
            authenticationType: "test");
        var principal = new System.Security.Claims.ClaimsPrincipal(identity);

        // Evaluate the policy requirements using AuthorizationHandlerContext
        var ctx = new AuthorizationHandlerContext(policy.Requirements, principal, null);
        foreach (var req in policy.Requirements)
        {
            // Run each IAuthorizationHandler in the policy
            foreach (var handler in GetHandlers(req))
            {
                await handler.HandleAsync(ctx);
            }
        }

        // The principal does NOT have the "permission=file.read" claim, so must fail
        Assert.False(ctx.HasSucceeded,
            "PolicyProvider should NOT grant access to a user with role 'SystemAdmin' but without the specific permission claim.");
    }

    // Helper: build a simple handler context-evaluator for assertion-based requirements
    private static IEnumerable<IAuthorizationHandler> GetHandlers(IAuthorizationRequirement requirement)
    {
        // The built-in PassThroughAuthorizationHandler runs IAuthorizationRequirement
        // instances that also implement IAuthorizationHandler.
        if (requirement is IAuthorizationHandler h)
            yield return h;
    }
}
