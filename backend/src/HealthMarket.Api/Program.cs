using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using HealthMarket.Api;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.Migrations;
using HealthMarket.Modules.Admin;
using HealthMarket.Modules.Assistant;
using HealthMarket.Modules.Catalogue;
using HealthMarket.Modules.Consultations;
using HealthMarket.Modules.Delivery;
using HealthMarket.Modules.Identity;
using HealthMarket.Modules.Labs;
using HealthMarket.Modules.Notifications;
using HealthMarket.Modules.Orders;
using HealthMarket.Modules.Payments;
using HealthMarket.Modules.Pharmacy;
using HealthMarket.Modules.Prescriptions;
using HealthMarket.Modules.Refills;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(o => { o.IncludeScopes = true; o.UseUtcTimestamp = true; });
}
// Largest legitimate body is a 10 MB prescription or lab result upload.
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 12 * 1024 * 1024);

// The whole system: one list, one place. Each entry maps 1:1 to a line of the contract quotation.
IModule[] modules =
[
    new IdentityModule(), new CatalogueModule(), new PharmacyModule(), new OrdersModule(), new PaymentsModule(),
    new PrescriptionsModule(), new DeliveryModule(), new RefillsModule(), new AssistantModule(),
    new ConsultationsModule(), new LabsModule(), new NotificationsModule(), new AdminModule(),
];

ProductionGuards.Validate(builder.Environment, config);

builder.Services.AddBuildingBlocks(config);
builder.Services.AddPlatformAuth(config);
foreach (var module in modules) module.AddServices(builder.Services, config);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.Converters.Add(new UtcDateTimeOffsetConverter(config["Deployment:TimeZone"]));
});
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOutputCache();

// Real-time consult chat and delivery tracking. With more than one API instance, set
// SignalR:RedisConnectionString so messages reach clients connected to any instance.
var signalR = builder.Services.AddSignalR();
if (config["SignalR:RedisConnectionString"] is { Length: > 0 } redis) signalR.AddStackExchangeRedis(redis, o => o.Configuration.ChannelPrefix = StackExchange.Redis.RedisChannel.Literal("shifa-commons"));
builder.Services.AddOpenApi(o => o.AddDocumentTransformer<BearerSecurityTransformer>());

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Only the load balancer's networks may set X-Forwarded-For; otherwise a client could spoof
    // its IP and dodge per-IP rate limits. Default (none configured) trusts loopback only.
    foreach (var cidr in config.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
    o.ForwardLimit = config.GetValue("ForwardedHeaders:ForwardLimit", 1);
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(config.GetSection("Cors:Origins").Get<string[]>() ?? [])
    .AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    static string Ip(HttpContext h) => h.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    var otpPerMinute = config.GetValue("RateLimits:OtpPerMinute", 10);
    o.AddPolicy(RateLimitPolicies.Otp, h => RateLimitPartition.GetFixedWindowLimiter(Ip(h),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = otpPerMinute, Window = TimeSpan.FromMinutes(1) }));
    // Signed-in people get their own bucket. Anonymous reads share one per IP, and Nigerian mobile networks put many phones
    // behind one carrier IP (CGNAT), so that bucket is five times larger. Load testing showed the old per-IP 1 request/second
    // throttling ordinary browsing.
    o.AddPolicy(RateLimitPolicies.Search, h => h.User.FindFirst("sub")?.Value is { } sub
        ? RateLimitPartition.GetTokenBucketLimiter("user:" + sub,
            _ => new TokenBucketRateLimiterOptions { TokenLimit = 60, TokensPerPeriod = 30, ReplenishmentPeriod = TimeSpan.FromSeconds(30) })
        : RateLimitPartition.GetTokenBucketLimiter("ip:" + Ip(h),
            _ => new TokenBucketRateLimiterOptions { TokenLimit = 300, TokensPerPeriod = 150, ReplenishmentPeriod = TimeSpan.FromSeconds(30) }));
    o.AddPolicy(RateLimitPolicies.User, h => RateLimitPartition.GetTokenBucketLimiter(h.User.FindFirst("sub")?.Value ?? Ip(h),
        _ => new TokenBucketRateLimiterOptions { TokenLimit = 120, TokensPerPeriod = 60, ReplenishmentPeriod = TimeSpan.FromSeconds(30) }));
});

builder.Services.AddHealthChecks().AddNpgSql(name: "postgres", tags: ["ready"]);

if (!string.IsNullOrEmpty(config["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(r => r.AddService("shifa-commons-api"))
        .WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddNpgsql().AddOtlpExporter())
        .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddOtlpExporter());
}

var app = builder.Build();

if (config.GetValue<bool>("Database:MigrateOnStartup"))
    MigrationRunner.Run(config.GetConnectionString("Main")!, sampleData: config.GetValue<bool>("Database:SampleData"));

app.UseForwardedHeaders();
app.Use(async (http, next) =>
{
    var h = http.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    h["Cross-Origin-Opener-Policy"] = "same-origin";
    // JSON API: nothing to render. The dev-only /docs UI needs scripts, so it is exempt.
    if (!http.Request.Path.StartsWithSegments("/docs") && !http.Request.Path.StartsWithSegments("/openapi"))
        h.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
    await next();
});
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment()) app.UseHsts();

app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseOutputCache();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference("/docs");
}

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

var api = app.MapGroup("/api/v1");
api.MapPublicConfig();
foreach (var module in modules) module.MapEndpoints(api);
HealthMarket.BuildingBlocks.Integrations.IntegrationAdmin.MapIntegrationAdmin(api);

app.Run();

public partial class Program;
