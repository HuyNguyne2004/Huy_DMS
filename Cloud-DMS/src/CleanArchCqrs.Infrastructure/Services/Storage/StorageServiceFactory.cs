using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public class StorageServiceFactory : IStorageServiceFactory
{
    private readonly IAesEncryptionService _encryptionService;
    private readonly string _localBasePath;
    private readonly ILogger<OneDriveStorageService> _oneDriveLogger;

    public StorageServiceFactory(
        IAesEncryptionService encryptionService,
        IConfiguration configuration,
        ILogger<OneDriveStorageService> oneDriveLogger)
    {
        _encryptionService = encryptionService;
        _localBasePath = configuration["Storage:LocalBasePath"]
                         ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data", "Storage");
        _oneDriveLogger = oneDriveLogger;
    }

    public IStorageService CreateService(StorageProvider provider)
    {
        string rawConfigJson = string.Empty;
        if (provider.Type != StorageProviderType.Local)
        {
            rawConfigJson = _encryptionService.Decrypt(provider.ConfigEncrypted);
        }
        return CreateServiceFromRawConfig(provider.Type, rawConfigJson);
    }

    public IStorageService CreateServiceFromRawConfig(StorageProviderType type, string rawConfigJson)
    {
        return type switch
        {
            StorageProviderType.GoogleDrive => new GoogleDriveStorageService(rawConfigJson),
            StorageProviderType.OneDrive => new OneDriveStorageService(rawConfigJson, _oneDriveLogger),
            StorageProviderType.Local => new LocalStorageService(_localBasePath),
            StorageProviderType.S3 => new S3StorageService(rawConfigJson),
            _ => throw new NotSupportedException($"Storage Provider Type {type} is not supported.")
        };
    }
}
