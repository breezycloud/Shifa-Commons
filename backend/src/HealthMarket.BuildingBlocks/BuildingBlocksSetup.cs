using FluentValidation;
using HealthMarket.Contracts;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Idempotency;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.BuildingBlocks.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace HealthMarket.BuildingBlocks;

public static class BuildingBlocksSetup
{
    public static IServiceCollection AddBuildingBlocks(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<DeploymentOptions>().Bind(config.GetSection(DeploymentOptions.Section))
            .Validate(o => o.Mode is "commons" or "marketplace", "Deployment:Mode must be commons or marketplace.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Name), "Deployment:Name is required.")
            .Validate(o => o.DefaultEmergencyNumbers is { Length: > 0 }, "Deployment:DefaultEmergencyNumbers must contain at least one number.")
            .ValidateOnStart();

        DapperSetup.Configure();

        var connectionString = config.GetConnectionString("Main");
        if (string.IsNullOrWhiteSpace(connectionString)) throw new InvalidOperationException("ConnectionStrings:Main is not configured.");
        // Each API instance keeps at most Database:MaxPoolSize connections (default 30) unless the connection string says
        // otherwise. Npgsql's own default is 100, the same as PostgreSQL's default max_connections, so a single busy instance
        // could take every connection and the next request failed with "too many clients" (found by load testing).
        var keys = connectionString.ToLowerInvariant().Replace(" ", "");
        if (!keys.Contains("maxpoolsize") && !keys.Contains("maximumpoolsize"))
            connectionString = new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = config.GetValue("Database:MaxPoolSize", 30) }.ConnectionString;
        services.AddSingleton(sp => new NpgsqlDataSourceBuilder(connectionString)
            .UseLoggerFactory(sp.GetRequiredService<ILoggerFactory>())
            .Build());
        services.AddSingleton<IDbConnectionFactory, NpgsqlConnectionFactory>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IOutbox, Outbox>();
        services.AddScoped<IPersonalData, HealthMarket.BuildingBlocks.Storage.ApplicantDocumentsPersonalData>();
        services.AddValidatorsFromAssemblyContaining<HealthMarket.BuildingBlocks.Storage.ApplicantDocumentsPersonalData>(includeInternalTypes: true);
        services.AddSingleton<IAuditLog, AuditLog>();
        services.AddSingleton<IIdempotencyStore, IdempotencyStore>();

        services.AddOptions<FileStoreOptions>().Bind(config.GetSection(FileStoreOptions.Section))
            .Validate(o => o.EncryptionKey.Length > 0 && Convert.FromBase64String(o.EncryptionKey).Length == 32,
                "FileStore:EncryptionKey must be base64 of exactly 32 bytes (AES-256).")
            .ValidateOnStart();
        if (config.GetValue<string>("FileStore:Provider") is null or "s3")
        {
            services.AddOptions<FileStoreOptions>()
                .Validate(o => o.S3BucketName.Length > 0, "FileStore:S3BucketName is required for the s3 provider.")
                .Validate(o => o.S3ServiceUrl.Length > 0 || o.S3Region.Length > 0, "Set FileStore:S3Region (AWS) or FileStore:S3ServiceUrl (R2, Spaces, MinIO).");
            services.AddSingleton<IBlobBackend, S3BlobBackend>();
        }
        else
            services.AddSingleton<IBlobBackend, LocalBlobBackend>();
        services.AddSingleton<ISecureFileStore, EncryptedFileStore>();

        services.AddOptions<EncryptionOptions>().Bind(config.GetSection(EncryptionOptions.Section))
            .Validate(o => o.FieldKey.Length > 0 && Convert.FromBase64String(o.FieldKey).Length == 32,
                "Encryption:FieldKey must be base64 of exactly 32 bytes (AES-256).")
            .ValidateOnStart();
        services.AddSingleton<IFieldEncryption, AesGcmFieldEncryption>();
        services.AddSingleton<HealthMarket.BuildingBlocks.Integrations.IntegrationSettings>();
        services.AddSingleton<HealthMarket.BuildingBlocks.Integrations.IIntegrationSettings>(sp => sp.GetRequiredService<HealthMarket.BuildingBlocks.Integrations.IntegrationSettings>());
        services.AddHostedService<HealthMarket.BuildingBlocks.Integrations.IntegrationSettingsRefresher>();
        services.AddHttpClient(HealthMarket.BuildingBlocks.Integrations.IntegrationAdmin.ProbeClient, http => http.Timeout = TimeSpan.FromSeconds(20));

        services.Configure<WorkerOptions>(config.GetSection(WorkerOptions.Section));
        services.Configure<OutboxOptions>(config.GetSection("Workers:Outbox"));
        services.AddSingleton<OutboxDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatcher>());
        services.AddHostedService<PlatformMaintenance>();

        return services;
    }
}

public sealed class WorkerOptions
{
    public const string Section = "Workers";
    /// <summary>Turn off on API-only replicas when workers run as a separate deployment.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>Base for scheduled jobs. Each run claims work with FOR UPDATE SKIP LOCKED so replicas can coexist.</summary>
public abstract class PeriodicWorker(ILogger logger, Microsoft.Extensions.Options.IOptions<WorkerOptions> options) : BackgroundService
{
    protected abstract TimeSpan Interval { get; }

    protected abstract Task RunOnceAsync(CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        using var timer = new PeriodicTimer(Interval);
        try
        {
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "{Worker} run failed", GetType().Name);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutting down.
        }
    }
}
