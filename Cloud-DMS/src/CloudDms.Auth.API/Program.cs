using CloudDms.Auth.API.Authentication;
using CloudDms.Auth.Application;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Infrastructure;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.API.Security;
using CloudDms.Auth.API.Middleware;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Options;
var builder = WebApplication.CreateBuilder(args);
var endpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().ToArray();
if (endpoints.Length != 1 || endpoints[0].Key != "Internal")
    throw new ArgumentException("Auth requires exactly one upstream endpoint.");
var internalUrl = builder.Configuration["Kestrel:Endpoints:Internal:Url"];
if (!Uri.TryCreate(internalUrl, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps || endpoint.Port != 7443)
    throw new ArgumentException("Auth upstream permits only HTTPS on port 7443.");
if (endpoints[0].GetSection("Certificate").Exists())
    throw new ArgumentException("Auth server certificate must use InternalTls configuration.");
var serverCertificate = builder.Configuration["InternalTls:CertificatePath"];
if (string.IsNullOrWhiteSpace(serverCertificate)) throw new ArgumentException("Auth upstream TLS certificate is required.");
using var tlsCertificate = new System.Security.Cryptography.X509Certificates.X509Certificate2(serverCertificate, builder.Configuration["InternalTls:CertificatePassword"]);
if (!tlsCertificate.HasPrivateKey || tlsCertificate.NotBefore.ToUniversalTime() > DateTime.UtcNow || tlsCertificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
    throw new ArgumentException("Auth upstream TLS certificate must have a valid private key and lifetime.");
builder.Services.AddAuthApplication().AddAuthInfrastructure(builder.Configuration);
builder.Services.Configure<ServiceCertificateOptions>(builder.Configuration.GetSection("ServiceCertificates"));
builder.Services.AddServiceCertificateAuthentication();
builder.Services.AddControllers();
builder.Services.AddAuthBrowserSecurity(builder.Configuration.GetSection("BrowserSecurity:AllowedOrigins").Get<string[]>() ?? []);
var certificateOptions = builder.Configuration.GetSection("ServiceCertificates").Get<ServiceCertificateOptions>() ?? throw new ArgumentException("Service certificate configuration is required.");
using var transportValidator = new ServiceCertificateValidator(Options.Create(certificateOptions));
builder.WebHost.ConfigureKestrel(options => options.ConfigureHttpsDefaults(https =>
{
    https.ServerCertificate = tlsCertificate;
    https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
    https.ClientCertificateValidation = (certificate, _, _) => transportValidator.Validate(certificate) is not null;
}));
var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    var devPassword = app.Configuration["Dev:SysAdminPassword"];
    if (!string.IsNullOrWhiteSpace(devPassword))
    {
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        await AuthDevSeeder.SeedAsync(
            sp.GetRequiredService<IAuthDbContext>(),
            sp.GetRequiredService<IPasswordHasher>(),
            sp.GetRequiredService<TimeProvider>(),
            app.Logger,
            devPassword);
    }
    else
    {
        app.Logger.LogWarning("Dev seed bỏ qua: Dev:SysAdminPassword chưa được cấu hình trong user-secrets.");
    }
}

app.UseMiddleware<AuthExceptionHandler>();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();
public partial class Program;
