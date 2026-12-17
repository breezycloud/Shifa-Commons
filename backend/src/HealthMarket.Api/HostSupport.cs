using Dapper;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace HealthMarket.Api;

/// <summary>Unhandled exceptions become RFC 9457 problem details without leaking internals.</summary>
internal sealed class GlobalExceptionHandler(IProblemDetailsService problems, ILogger<GlobalExceptionHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        var (status, title) = exception switch
        {
            UnauthorizedAccessException => (StatusCodes.Status401Unauthorized, "Sign in to continue."),
            BadHttpRequestException bad => (bad.StatusCode, "The request could not be read."),
            OperationCanceledException when http.RequestAborted.IsCancellationRequested => (499, "Client closed the request."),
            // The database is out of connections (server limit, or this instance's pool is exhausted): a moment's wait fixes it.
            Npgsql.PostgresException { SqlState: "53300" } or Npgsql.NpgsqlException { InnerException: TimeoutException }
                => (StatusCodes.Status503ServiceUnavailable, "We are busy right now. Try again in a moment."),
            _ => (StatusCodes.Status500InternalServerError, "Something went wrong on our side. Try again shortly.")
        };
        if (status >= 500) log.LogError(exception, "Unhandled exception for {Method} {Path}", http.Request.Method, http.Request.Path);

        http.Response.StatusCode = status;
        if (status == StatusCodes.Status503ServiceUnavailable) http.Response.Headers.RetryAfter = "2";
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            Exception = exception,
            ProblemDetails = { Status = status, Title = title }
        });
    }
}

internal sealed class BearerSecurityTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        document.Info.Title = "Shifa Commons API";
        document.Info.Description = "Open-source, self-hostable Digital Public Infrastructure for last-mile healthcare, verified essential medicines, teleconsultations, and safety-first health guidance.";
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Access token from POST /api/v1/auth/otp/verify"
        };
        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] });
        return Task.CompletedTask;
    }
}

public sealed record PublicDeploymentConfig(
    string Name,
    string Mode,
    bool CommonsMode,
    string RegionName,
    string TimeZone,
    string CurrencyCode,
    string CurrencySymbol,
    string CurrencyLocale,
    IReadOnlyList<string> EmergencyNumbers,
    bool VouchersEnabled,
    bool AllowInternationalPhones,
    bool DemoMode,
    string SupportContact,
    string PrivacyNoticeUrl);

internal static class PublicConfigEndpoints
{
    public static void MapPublicConfig(this IEndpointRouteBuilder api)
    {
        api.MapGet("/config/public", async (
            IOptions<DeploymentOptions> deployment,
            IConfiguration config,
            IDbConnectionFactory db,
            CancellationToken ct) =>
        {
            var d = deployment.Value;
            string[] numbers = d.DefaultEmergencyNumbers;
            try
            {
                await using var conn = await db.OpenAsync(ct);
                var fromDb = await conn.ExecuteScalarAsync<string[]?>(new CommandDefinition("""
                    SELECT emergency_numbers
                    FROM geo.region
                    WHERE is_live AND emergency_numbers IS NOT NULL AND cardinality(emergency_numbers) > 0
                    ORDER BY CASE kind WHEN 'city' THEN 1 WHEN 'state' THEN 2 WHEN 'country' THEN 3 ELSE 4 END, id
                    LIMIT 1
                    """, cancellationToken: ct));
                if (fromDb is { Length: > 0 }) numbers = fromDb;
            }
            catch (Exception) { }

            var vouchersEnabled = config.GetValue("Payments:VouchersEnabled", d.IsCommons);
            return TypedResults.Ok(new PublicDeploymentConfig(
                d.Name,
                d.Mode,
                d.IsCommons,
                d.RegionName,
                d.TimeZone,
                d.CurrencyCode,
                d.CurrencySymbol,
                d.CurrencyLocale,
                numbers,
                vouchersEnabled,
                d.AllowInternationalPhones,
                d.DemoMode,
                d.SupportContact,
                d.PrivacyNoticeUrl));
        })
        .WithTags("Platform")
        .AllowAnonymous()
        .RequireRateLimiting(RateLimitPolicies.Search)
        .CacheOutput(p => p.Expire(TimeSpan.FromSeconds(60)))
        .WithSummary("Public deployment profile, regional currency/timezone, emergency numbers, and feature flags");
    }
}
