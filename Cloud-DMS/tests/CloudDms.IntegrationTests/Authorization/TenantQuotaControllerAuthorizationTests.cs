using System.Reflection;
using System.Security.Claims;
using CleanArchCqrs.API.Authorization;
using CleanArchCqrs.API.Controllers.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CloudDms.IntegrationTests.Authorization;

/// <summary>
/// Mọi endpoint của TenantQuotaController dành riêng cho SystemAdmin thông qua policy "system.manage"
/// (khớp danh mục quyền được seed trong DbInitializer.cs).
/// "storage.manage" KHÔNG đủ vì được seed cho cả TenantAdmin/DepartmentAdmin, trong khi "system.manage" chỉ cấp cho SystemAdmin.
/// Test kiểm tra attribute qua reflection và đánh giá policy runtime với PermissionPolicyProvider.
/// </summary>
public class TenantQuotaControllerAuthorizationTests
{
    private const string RequiredPolicy = "system.manage";

    public static IEnumerable<object[]> AllActions => new[]
    {
        new object[] { nameof(TenantQuotaController.SetQuotaRequestFeatureEnabled) },
        new object[] { nameof(TenantQuotaController.GetQuotaFeatureMetrics) },
        new object[] { nameof(TenantQuotaController.GetTenantQuota) },
        new object[] { nameof(TenantQuotaController.GrantQuota) },
        new object[] { nameof(TenantQuotaController.ReduceQuota) },
    };

    [Theory]
    [MemberData(nameof(AllActions))]
    public void Action_RequiresSystemManagePolicy(string actionName)
    {
        var method = typeof(TenantQuotaController).GetMethod(actionName);
        Assert.NotNull(method);

        var authorizeAttribute = (AuthorizeAttribute?)Attribute.GetCustomAttribute(method!, typeof(AuthorizeAttribute));
        Assert.NotNull(authorizeAttribute);

        Assert.Equal(RequiredPolicy, authorizeAttribute!.Policy);
        Assert.Null(authorizeAttribute.Roles);
    }

    [Fact]
    public void GetTenantQuota_And_AllocateQuota_RequireSystemManagePolicy()
    {
        foreach (var name in new[] { nameof(TenantQuotaController.GetTenantQuota), nameof(TenantQuotaController.GrantQuota), nameof(TenantQuotaController.ReduceQuota) })
        {
            var method = typeof(TenantQuotaController).GetMethod(name);
            var attrs = method!.GetCustomAttributes<AuthorizeAttribute>().ToArray();
            Assert.Single(attrs);
            Assert.Equal(RequiredPolicy, attrs[0].Policy);
            Assert.Null(attrs[0].Roles);
        }
    }

    private static readonly Guid TenantA = Guid.NewGuid();

    private static ClaimsPrincipal Principal(string role, Guid? tenantId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new(ClaimTypes.Role, role),
            // Đúng như seed DbInitializer: TenantAdmin/DepartmentAdmin có permission storage.manage.
            new("permission", "storage.manage")
        };
        if (role == "SystemAdmin")
        {
            claims.Add(new Claim("permission", RequiredPolicy));
        }
        if (tenantId.HasValue)
        {
            claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test"));
    }

    private static async Task<bool> CanCallAsync(string actionName, ClaimsPrincipal user)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        await using var provider = services.BuildServiceProvider();

        var method = typeof(TenantQuotaController).GetMethod(actionName)!;
        var authorizeData = typeof(TenantQuotaController).GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(method.GetCustomAttributes<AuthorizeAttribute>())
            .Cast<IAuthorizeData>()
            .ToArray();

        var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await AuthorizationPolicy.CombineAsync(policyProvider, authorizeData)
                     ?? await policyProvider.GetFallbackPolicyAsync();
        var result = await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, policy!);
        return result.Succeeded;
    }

    /// <summary>
    /// TenantAdmin/DepartmentAdmin của tenant A (chỉ có claim storage.manage, không có system.manage) KHÔNG được gọi GET/PUT quota
    /// Tenant — policy thật trả Forbidden trước khi tới handler.
    /// </summary>
    [Theory]
    [InlineData(nameof(TenantQuotaController.GetTenantQuota), "TenantAdmin")]
    [InlineData(nameof(TenantQuotaController.GrantQuota), "TenantAdmin")]
    [InlineData(nameof(TenantQuotaController.GetTenantQuota), "DepartmentAdmin")]
    [InlineData(nameof(TenantQuotaController.GrantQuota), "DepartmentAdmin")]
    public async Task TenantScopedAdmin_WithStorageManage_IsForbidden_OnTenantQuotaEndpoints_FinalReviewC1(string action, string role)
    {
        Assert.False(await CanCallAsync(action, Principal(role, TenantA)));
    }

    [Theory]
    [InlineData(nameof(TenantQuotaController.GetTenantQuota))]
    [InlineData(nameof(TenantQuotaController.GrantQuota))]
    public async Task SystemAdmin_IsAllowed_OnTenantQuotaEndpoints(string action)
    {
        Assert.True(await CanCallAsync(action, Principal("SystemAdmin", null)));
    }

    /// <summary>
    /// Đối chứng: chứng minh principal TenantAdmin trong test thật sự thoả policy "storage.manage" — tức là
    /// nếu endpoint còn dùng policy cũ thì TenantAdmin tenant A đã gọi được.
    /// </summary>
    [Fact]
    public async Task Control_StorageManagePolicy_WouldHaveAllowedTenantAdmin()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore();
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        await using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(Principal("TenantAdmin", TenantA), "storage.manage");
        Assert.True(result.Succeeded);
    }
}
