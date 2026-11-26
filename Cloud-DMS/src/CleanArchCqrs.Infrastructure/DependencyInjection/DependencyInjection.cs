using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Interfaces.Repositories;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Infrastructure.Authentication;
using CleanArchCqrs.Infrastructure.Auth;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Repositories;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Infrastructure.Search;
using CleanArchCqrs.Infrastructure.Workers;
using CleanArchCqrs.Application.Common.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CleanArchCqrs.Infrastructure.DependencyInjection
{
    public static class DependencyInjection
    {
        private static bool ValidInternalEndpoint(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && uri.AbsolutePath.EndsWith('/');

        public static IServiceCollection AddInfrastructureServices(
         this IServiceCollection services,
         IConfiguration configuration)
        {
            // Services
            services.AddSingleton<IZipPackageBuilder, CleanArchCqrs.Infrastructure.Archives.ZipPackageBuilder>();
            services.AddSingleton<IZipRangeExtractor, CleanArchCqrs.Infrastructure.Archives.ZipRangeExtractor>();
            services.AddSingleton<IDateTimeProvider, DateTimeProvider>();

            services.AddScoped<IDataHandoverEngine, DataHandoverEngine>();
            services.AddSingleton<CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate>();
            services.AddScoped<IStorageMigrationEndpointFactory, CleanArchCqrs.Infrastructure.StorageMigrations.StorageMigrationEndpointFactory>();
            services.AddScoped<IMigrationCheckpointProtector, CleanArchCqrs.Infrastructure.StorageMigrations.MigrationCheckpointProtector>();
            services.AddScoped<CleanArchCqrs.Application.Features.SystemAdmin.StorageMigrations.StorageMigrationService>();
            services.AddScoped<IStorageMigrationService>(sp => sp.GetRequiredService<CleanArchCqrs.Application.Features.SystemAdmin.StorageMigrations.StorageMigrationService>());
            services.AddHostedService<StorageMigrationWorker>();

            services.AddOptions<RedisOptions>().Bind(configuration.GetSection(RedisOptions.SectionName))
                .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString)
                    && o.CommandTimeoutMilliseconds is >= 1 and <= 30000
                    && o.ConnectTimeoutMilliseconds is >= 1 and <= 30000
                    && o.CircuitFailureThreshold >= 1 && o.CircuitOpenMilliseconds >= 1, "Invalid security Redis configuration.").ValidateOnStart();
            services.PostConfigure<RedisOptions>(options =>
            {
                foreach (var script in SecurityRebuilder.MaintenanceScripts) options.MaintenanceScripts[script.Key] = script.Value;
            });
            services.AddSingleton<RedisSecurityClient>();
            services.AddSingleton<ISecurityRedis>(provider =>
                provider.GetRequiredService<RedisSecurityClient>());
            services.AddSingleton<ISecurityRedisMaintenance>(provider =>
                provider.GetRequiredService<RedisSecurityClient>());
            services.AddSingleton<ISecurityReadiness, RedisReadiness>();
            services.AddScoped<IAccessSnapshotStore, RedisAccessSnapshotStore>();
            services.AddScoped<IAuthorizationService, AuthorizationService>();
            services.AddScoped<IAuthorizationMutationCoordinator, AuthorizationMutationCoordinator>();
            services.AddScoped<IAuthorizationProjectionWriter, AuthorizationProjectionWriter>();
            services.AddHostedService<AuthorizationOutboxWorker>();
            services.AddSingleton<AccessPolicyEvaluator>();
            // Security recovery worker (replaces SecurityProjectionBootstrapper startup rebuild)
            services.AddScoped<SecurityRebuilder>();
            services.AddScoped<ISecurityRebuilder>(provider => provider.GetRequiredService<SecurityRebuilder>());
            services.AddScoped<ISecurityRecoveryCoordinator>(provider => provider.GetRequiredService<SecurityRebuilder>());
            if (!string.IsNullOrWhiteSpace(configuration["AuthService:ClientCertificatePath"]))
                services.AddSingleton<IAuthSecurityRecoveryParticipant>(_ => HttpAuthSecurityRecoveryParticipant.FromConfiguration(configuration));
            else
                services.AddSingleton<IAuthSecurityRecoveryParticipant, MissingAuthSecurityRecoveryParticipant>();
            services.AddHostedService<SecurityRecoveryWorker>();

            // Identity provisioning: outbox-based sync to Auth service
            if (!string.IsNullOrWhiteSpace(configuration["AuthService:ClientCertificatePath"]))
                services.AddSingleton<IAuthIdentityClient>(_ => AuthIdentityClient.FromConfiguration(configuration));
            else
                services.AddSingleton<IAuthIdentityClient, MissingAuthIdentityClient>();
            services.AddScoped<IIdentitySync, IdentitySync>();
            services.AddHostedService<IdentityProvisioningWorker>();

            services.AddScoped<IFileAccessContextResolver, FileAccessContextResolver>();
            services.AddScoped<IFileAclQuery, FileAclQuery>();
            services.AddScoped<IFileAccessService, FileAccessService>();
            services.AddScoped<ISystemNotifier, SystemNotifier>();
            services.AddScoped<IKeywordSearchService, MySqlKeywordSearchService>();
            services.AddDataProtection();
            services.AddSingleton<IFileTextCursorProtector, CleanArchCqrs.Infrastructure.Preview.FileTextCursorProtector>();
            services.AddSingleton(new FileTextOptions(EmbeddingOptions.PinnedModel));
            services.AddOptions<CleanArchCqrs.Infrastructure.Preview.PreviewOptions>().Bind(configuration.GetSection("Preview"))
                .Validate(o => !o.Enabled || (ValidInternalEndpoint(o.Endpoint) && o.ConverterVersion.Length is >= 1 and <= 48
                    && o.ConverterVersion.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.')
                    && !string.IsNullOrWhiteSpace(o.SharedSecret) && o.SharedSecret.Length >= 32),
                    "Invalid Preview options (SharedSecret must be configured via environment/user-secrets, min 32 chars, when Preview is enabled).").ValidateOnStart();
            services.AddScoped<IPreviewProvider, CleanArchCqrs.Infrastructure.Preview.PreviewProvider>();
            services.AddScoped<CleanArchCqrs.Infrastructure.Preview.PreviewJobProcessor>();
            services.AddScoped(sp => new CleanArchCqrs.Infrastructure.Preview.PreviewConverterClient(
                new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
                { Timeout = TimeSpan.FromSeconds(65) }, sp.GetRequiredService<IOptions<CleanArchCqrs.Infrastructure.Preview.PreviewOptions>>()));
            services.AddScoped<ISearchSessionStore, SearchSessionStore>();
            services.AddScoped<CleanArchCqrs.Application.Features.Files.Queries.SearchFiles.SearchCandidateReader>();
            services.AddOptions<DocumentIndexOptions>()
                .Bind(configuration.GetSection("SearchIndex"))
                .Bind(configuration.GetSection("DocumentIndex"))
                .Validate(o => o.MaxScanBytes > 0 && o.MaxScanBytes < 2L * 1024 * 1024 * 1024
                    && o.ScanTimeoutSeconds is >= 1 and <= 86400 && o.RetentionMinutes >= 10
                    && Uri.TryCreate(o.TokenizerEndpoint, UriKind.Absolute, out var endpoint)
                    && endpoint.Scheme is "http" or "https" && string.IsNullOrEmpty(endpoint.UserInfo)
                    && o.ModelVersion == EmbeddingOptions.PinnedModel,
                    "Invalid SearchIndex limits or internal tokenizer endpoint.").ValidateOnStart();
            services.AddScoped<IFileTextExtractor, CleanArchCqrs.Infrastructure.Search.Extraction.FileTextExtractor>();
            services.AddScoped<ITextChunker>(sp => new HttpTextChunker(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(120) },
                sp.GetRequiredService<IOptions<DocumentIndexOptions>>(), sp.GetRequiredService<IOptions<EmbeddingOptions>>()));
            services.AddOptions<EmbeddingOptions>().Bind(configuration.GetSection("Embedding"))
                .Validate(o => o.ModelVersion == EmbeddingOptions.PinnedModel && o.BatchSize is >= 1 and <= 16
                    && o.TimeoutSeconds is >= 1 and <= 120 && ValidInternalEndpoint(o.Endpoint)
                    && !string.IsNullOrWhiteSpace(o.SharedSecret) && o.SharedSecret.Length >= 32,
                    "Invalid Embedding options (SharedSecret must be configured via environment/user-secrets, min 32 chars).").ValidateOnStart();
            services.AddOptions<QdrantOptions>().Bind(configuration.GetSection("Qdrant"))
                .Validate(o => o.TimeoutSeconds is >= 1 and <= 120 && ValidInternalEndpoint(o.Endpoint), "Invalid Qdrant options.").ValidateOnStart();
            services.AddSingleton<IEmbeddingService>(sp => new InternalEmbeddingService(
                new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
                { Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<EmbeddingOptions>>().Value.TimeoutSeconds), MaxResponseContentBufferSize = 1024 * 1024 },
                sp.GetRequiredService<IOptions<EmbeddingOptions>>()));
            services.AddSingleton<QdrantVectorSearchService>(sp => new QdrantVectorSearchService(
                new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
                { Timeout = TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<QdrantOptions>>().Value.TimeoutSeconds), MaxResponseContentBufferSize = 4 * 1024 * 1024 },
                sp.GetRequiredService<IOptions<QdrantOptions>>(), sp.GetRequiredService<IOptions<EmbeddingOptions>>()));
            services.AddSingleton<IVectorSearchService>(sp => sp.GetRequiredService<QdrantVectorSearchService>());
            services.AddScoped<IDocumentIndexSink, QdrantDocumentIndexSink>();
            services.AddScoped<DocumentIndexProcessor>();
            services.AddHostedService<DocumentIndexWorker>();
            services.AddHostedService<DocumentReconciliationWorker>();
            var readTtlSeconds = configuration.GetValue<int?>("ReadAccess:UrlTtlSeconds") ?? 120;
            if (readTtlSeconds is < 1 or > 600)
                throw new InvalidOperationException("ReadAccess:UrlTtlSeconds must be between 1 and 600.");
            var publicOriginText = configuration["ReadAccess:PublicApiOrigin"];
            Uri? publicOrigin = null;
            if (!string.IsNullOrWhiteSpace(publicOriginText))
            {
                if (!Uri.TryCreate(publicOriginText, UriKind.Absolute, out publicOrigin)
                    || publicOrigin.Scheme is not ("https" or "http")
                    || publicOrigin.AbsolutePath != "/" || !string.IsNullOrEmpty(publicOrigin.Query)
                    || !string.IsNullOrEmpty(publicOrigin.Fragment) || !string.IsNullOrEmpty(publicOrigin.UserInfo))
                    throw new InvalidOperationException("ReadAccess:PublicApiOrigin must be an HTTP(S) origin.");
            }
            services.AddSingleton(new CleanArchCqrs.Application.Features.Files.Queries.GetFileReadAccess.ReadAccessOptions(
                TimeSpan.FromSeconds(readTtlSeconds), publicOrigin));
            services.AddOptions<CleanArchCqrs.Application.Features.Files.LargeUpload.LargeUploadOptions>()
                .Configure<IConfiguration>((opts, cfg) =>
                {
                    cfg.GetSection("Upload").Bind(opts.Upload);
                    cfg.GetSection("Download").Bind(opts.Download);
                })
                .Validate(CleanArchCqrs.Application.Features.Files.LargeUpload.LargeUploadOptions.Validate,
                    "LargeUploadOptions: MaxStagingBytesPerProvider phải >= MaxStorageBytes và mọi giá trị phải > 0.")
                .ValidateOnStart();

            services.AddScoped<IQuotaReleaseWriter, MySqlQuotaReleaseWriter>();
            services.AddScoped<CleanArchCqrs.Application.Features.Files.Commands.UploadFile.UploadAuthorization>();
            services.AddScoped<CleanArchCqrs.Application.Features.Files.Commands.UploadFile.UploadQuota>();
            services.AddScoped<CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload.MultipartUploadService>();
            services.AddHostedService<MultipartUploadRecoveryWorker>();
            services.AddHostedService<QuotaGrantExpiryWorker>();
            services.AddHostedService<QuotaRequestReminderWorker>();
            services.AddHostedService<QuotaRequestEscalationWorker>();
            services.AddHostedService<FolderProvisioningRetryWorker>();
            services.AddHostedService<TrashPurgeWorker>();
            services.AddHostedService<StorageCapacitySyncWorker>();
            services.AddHostedService<FileRetentionMonitoringWorker>();
            services.AddScoped<CleanArchCqrs.Application.Features.Files.Commands.ManageAccess.FileMutationService>();
            services.AddScoped<IEmailService, EmailService>();
            services.AddScoped<IQuotaNotificationService, QuotaNotificationService>();
            services.AddScoped<ISystemNotifier, SystemNotifier>();
            services.AddScoped<CleanArchCqrs.Application.Features.Quota.Services.IQuotaFeatureGate,
                CleanArchCqrs.Application.Features.Quota.Services.QuotaFeatureGate>();
            services.AddScoped<IUserRepository, UserRepository>();
            services.AddScoped<IUserAuthorizationRepository, UserAuthorizationRepository>();

            // Storage & Security
            services.AddSingleton<IAesEncryptionService, AesEncryptionService>();
            services.AddSingleton<CleanArchCqrs.Application.Common.Interfaces.IProviderLimitDetector, CleanArchCqrs.Infrastructure.Services.Storage.ProviderLimitDetector>();
            services.AddScoped<IStorageServiceFactory, CleanArchCqrs.Infrastructure.Services.Storage.StorageServiceFactory>();
            services.AddScoped<IObjectReadUrlService, CleanArchCqrs.Infrastructure.Services.Storage.ObjectReadUrlService>();
            services.AddScoped<IVirusScannerService, ClamAvVirusScannerService>();

            // Download tickets & proxy limiter (Task 11)
            services.AddSingleton<IDownloadTicketStore, CleanArchCqrs.Infrastructure.Services.Downloads.DownloadTicketStore>();
            services.AddSingleton<CleanArchCqrs.Infrastructure.Services.Downloads.ProxiedDownloadLimiter>();

            // Database
            var connectionString =
                configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException(
                    "Connection string 'DefaultConnection' not found.");

            var serverVersion =
                new MySqlServerVersion(
                    new Version(8, 0, 36));

            services.AddDbContext<AppDbContext>(options =>
            {
                options.UseMySql(
                    connectionString,
                    serverVersion,
                    mySqlOptions =>
                    {
                        mySqlOptions.MigrationsAssembly(
                            "CleanArchCqrs.Infrastructure");

                        mySqlOptions.EnableRetryOnFailure(
                            maxRetryCount: 5,
                            maxRetryDelay: TimeSpan.FromSeconds(10),
                            errorNumbersToAdd: null);
                    });
            });

            // Application DbContext
            services.AddScoped<IApplicationDbContext>(
                provider =>
                    provider.GetRequiredService<AppDbContext>());

            return services;
        }
    }
}
