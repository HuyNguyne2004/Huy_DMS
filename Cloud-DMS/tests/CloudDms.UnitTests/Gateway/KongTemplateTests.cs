using System.Text.Json;
using System.Text.RegularExpressions;

namespace CloudDms.UnitTests.Gateway;

public class KongTemplateTests
{
    private static JsonDocument LoadTemplate()
    {
        // Walk up from test assembly to repo root, then find Gateway/kong.yml.template
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "dotnet-clean-architecture-cqrs-starter.sln")))
            dir = dir.Parent;
        if (dir == null) throw new InvalidOperationException("Could not locate repo root.");
        var templatePath = Path.Combine(dir.FullName, "Gateway", "kong.yml.template");
        var text = File.ReadAllText(templatePath);
        // Replace all __PLACEHOLDER__ tokens with "x"
        text = Regex.Replace(text, @"__[A-Z_]+__", "\"x\"");
        return JsonDocument.Parse(text);
    }

    [Fact]
    public void DmsApiRoute_IsCatchAllPrefixWithJwt()
    {
        using var doc = LoadTemplate();
        var services = doc.RootElement.GetProperty("services");
        JsonElement dmsService = default;
        foreach (var svc in services.EnumerateArray())
            if (svc.GetProperty("name").GetString() == "dms") { dmsService = svc; break; }

        Assert.NotEqual(default, dmsService);

        // Find dms-api route
        var routes = dmsService.GetProperty("routes");
        JsonElement dmsApiRoute = default;
        foreach (var r in routes.EnumerateArray())
            if (r.GetProperty("name").GetString() == "dms-api") { dmsApiRoute = r; break; }
        Assert.NotEqual(default, dmsApiRoute);

        // paths == ["/api/"]
        var paths = dmsApiRoute.GetProperty("paths");
        Assert.Equal(1, paths.GetArrayLength());
        Assert.Equal("/api/", paths[0].GetString());

        // plugins contains "jwt" with key_claim_name "auth_key" and maximum_expiration 300
        var plugins = dmsService.GetProperty("plugins");
        JsonElement jwtPlugin = default;
        foreach (var p in plugins.EnumerateArray())
            if (p.GetProperty("name").GetString() == "jwt") { jwtPlugin = p; break; }
        Assert.NotEqual(default, jwtPlugin);
        var config = jwtPlugin.GetProperty("config");
        Assert.Equal("auth_key", config.GetProperty("key_claim_name").GetString());
        Assert.Equal(300, config.GetProperty("maximum_expiration").GetInt32());
    }

    [Fact]
    public void DownloadTicketRoute_IsGetOnlyWithoutPlugins()
    {
        using var doc = LoadTemplate();
        var services = doc.RootElement.GetProperty("services");

        // Find the service that contains the dms-download-ticket route
        JsonElement ticketService = default;
        JsonElement ticketRoute = default;
        foreach (var svc in services.EnumerateArray())
        {
            if (!svc.TryGetProperty("routes", out var svcRoutes)) continue;
            foreach (var r in svcRoutes.EnumerateArray())
            {
                if (r.GetProperty("name").GetString() == "dms-download-ticket")
                {
                    ticketService = svc;
                    ticketRoute = r;
                    break;
                }
            }
            if (!ticketRoute.Equals(default(JsonElement))) break;
        }
        Assert.NotEqual(default, ticketRoute);

        // The service must NOT be "dms" (which has JWT); it must be its own service
        Assert.NotEqual("dms", ticketService.GetProperty("name").GetString());

        // The service containing dms-download-ticket must not have a jwt plugin at service level
        if (ticketService.TryGetProperty("plugins", out var svcPlugins))
        {
            foreach (var p in svcPlugins.EnumerateArray())
                Assert.NotEqual("jwt", p.GetProperty("name").GetString());
        }

        // methods == ["GET"]
        var methods = ticketRoute.GetProperty("methods");
        Assert.Equal(1, methods.GetArrayLength());
        Assert.Equal("GET", methods[0].GetString());

        // No plugins on the route itself
        Assert.False(ticketRoute.TryGetProperty("plugins", out var routePlugins) && routePlugins.GetArrayLength() > 0);

        // Path regex matches a valid download URL and does not match with trailing segment
        var pathPattern = ticketRoute.GetProperty("paths")[0].GetString()!;
        // Strip the Kong "~" prefix to get the regex
        var regexStr = pathPattern.TrimStart('~');
        var rx = new Regex(regexStr);
        Assert.True(rx.IsMatch("/api/files/3f2504e0-4f89-11d3-9a0c-0305e82c3301/download"));
        Assert.False(rx.IsMatch("/api/files/3f2504e0-4f89-11d3-9a0c-0305e82c3301/download/x"));
    }

    [Fact]
    public void NoRouteExposesInternalPaths()
    {
        using var doc = LoadTemplate();
        var services = doc.RootElement.GetProperty("services");
        foreach (var svc in services.EnumerateArray())
        {
            if (!svc.TryGetProperty("routes", out var routes)) continue;
            foreach (var route in routes.EnumerateArray())
            {
                if (!route.TryGetProperty("paths", out var paths)) continue;
                foreach (var path in paths.EnumerateArray())
                {
                    var p = path.GetString()!;
                    Assert.False(p.StartsWith("/internal") || p.StartsWith("~/internal"),
                        $"Route '{route.GetProperty("name").GetString()}' exposes internal path: {p}");
                }
            }
        }
    }

    [Fact]
    public void LoginRoute_PathIsCaseInsensitiveWithOptionalTrailingSlash()
    {
        using var doc = LoadTemplate();
        var services = doc.RootElement.GetProperty("services");
        JsonElement loginRoute = default;
        foreach (var svc in services.EnumerateArray())
        {
            if (!svc.TryGetProperty("routes", out var routes)) continue;
            foreach (var r in routes.EnumerateArray())
            {
                if (r.GetProperty("name").GetString() == "auth-login") { loginRoute = r; break; }
            }
            if (!loginRoute.Equals(default(JsonElement))) break;
        }
        Assert.NotEqual(default, loginRoute);

        var pathPattern = loginRoute.GetProperty("paths")[0].GetString()!;
        // Strip the Kong "~" prefix to get the regex
        var regexStr = pathPattern.TrimStart('~');
        var rx = new Regex(regexStr, RegexOptions.IgnoreCase);

        // Canonical path
        Assert.True(rx.IsMatch("/api/auth/login"));
        // Uppercase variant must match (rate-limit should apply, not bypass)
        Assert.True(rx.IsMatch("/API/AUTH/LOGIN"));
        Assert.True(rx.IsMatch("/api/auth/Login"));
        // Optional trailing slash
        Assert.True(rx.IsMatch("/api/auth/login/"));
        // Should not match other paths
        Assert.False(rx.IsMatch("/api/auth/loginextra"));
        Assert.False(rx.IsMatch("/api/auth/logout"));
    }

    [Fact]
    public void GlobalPluginStripsIdentityHeaders()
    {
        using var doc = LoadTemplate();
        var plugins = doc.RootElement.GetProperty("plugins");
        JsonElement transformer = default;
        foreach (var p in plugins.EnumerateArray())
            if (p.GetProperty("name").GetString() == "request-transformer") { transformer = p; break; }
        Assert.NotEqual(default, transformer);

        var headers = transformer.GetProperty("config").GetProperty("remove").GetProperty("headers");
        var headerList = new List<string>();
        foreach (var h in headers.EnumerateArray())
            headerList.Add(h.GetString()!);

        Assert.Contains("X-User-Id", headerList);
        Assert.Contains("X-Role", headerList);
        Assert.Contains("X-Permissions", headerList);
        Assert.Contains("X-Client-Cert", headerList);
    }
}
