using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using OpenQA.Selenium;

namespace CloudDms.SecurityTests.Helpers;

public static class TestSessionInjector
{
    // SecretKey khớp với appsettings.json của Backend CleanArchCqrs.API
    private const string JwtSecret = "52fca37e9aef90dd6b9dbe1e1dfc4023855c44e2702c738cfca35d468f87845f";
    private const string Issuer = "CleanArchCqrs";
    private const string Audience = "CleanArchCqrs.Client";

    public static readonly Guid DemoTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid DemoDepartmentId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static string GenerateValidJwtToken(string email, string role, Guid userId, Guid? tenantId = null, Guid? departmentId = null)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new("sid", Guid.NewGuid().ToString("N")),
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("userId", userId.ToString()),
            new(JwtRegisteredClaimNames.Email, email),
            new(ClaimTypes.Email, email),
            new(ClaimTypes.Role, role)
        };

        if (tenantId.HasValue)
        {
            claims.Add(new Claim("tenantId", tenantId.Value.ToString()));
        }

        if (departmentId.HasValue)
        {
            claims.Add(new Claim("departmentId", departmentId.Value.ToString()));
        }

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddHours(2),
            Issuer = Issuer,
            Audience = Audience,
            SigningCredentials = credentials
        };

        var handler = new JwtSecurityTokenHandler();
        var token = handler.CreateToken(tokenDescriptor);
        return handler.WriteToken(token);
    }

    /// <summary>
    /// Inject trực tiếp phiên làm việc vào localStorage của trình duyệt React SPA.
    /// Giúp Selenium vượt qua màn hình Login và mở thẳng Portal của Role tương ứng ngay cả khi DB chưa có user!
    /// </summary>
    public static void InjectRoleSession(IWebDriver driver, string baseUrl, string role, string email)
    {
        var userId = Guid.NewGuid();
        Guid? tenantId = role == "SystemAdmin" ? null : DemoTenantId;
        Guid? deptId = (role == "DepartmentAdmin" || role == "User") ? DemoDepartmentId : null;

        var token = GenerateValidJwtToken(email, role, userId, tenantId, deptId);

        var userJson = JsonSerializer.Serialize(new
        {
            id = userId.ToString(),
            email = email,
            role = role,
            firstName = "Test",
            lastName = role,
            tenantId = tenantId?.ToString(),
            departmentId = deptId?.ToString(),
            isActive = true
        });

        // Điều hướng tới origin để có quyền ghi vào localStorage
        driver.Navigate().GoToUrl(baseUrl);

        var js = (IJavaScriptExecutor)driver;
        js.ExecuteScript($@"
            localStorage.setItem('access_token', arguments[0]);
            localStorage.setItem('refresh_token', 'mock_refresh_token_for_security_test');
            localStorage.setItem('auth_user', arguments[1]);
        ", token, userJson);

        // F5 tải lại trang để React AuthContext nhận session mới
        driver.Navigate().Refresh();
    }
}

