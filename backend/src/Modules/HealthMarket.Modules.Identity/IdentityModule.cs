using FluentValidation;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.Contracts;
using HealthMarket.Modules.Identity.Endpoints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.Modules.Identity;

public sealed class IdentityModule : IModule
{
    public string Name => "identity";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IdentityOptions>().Bind(configuration.GetSection(IdentityOptions.Section))
            .Validate(o => Convert.FromBase64String(o.OtpPepper).Length >= 32, "Identity:OtpPepper must be base64 of at least 32 bytes.")
            .ValidateOnStart();
        services.AddSingleton<OtpCodes>();
        services.AddMemoryCache();
        services.AddScoped<IAccountStatus, AccountStatus>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IDependants, Dependants>();
        services.AddScoped<IRoleGrants, RoleGrants>();
        services.AddScoped<IHealthContext, HealthContextProvider>();
        services.AddScoped<IPersonalData, IdentityPersonalData>();
        services.AddHostedService<IdentityRetention>();
        services.AddScoped<IIntegrationEventHandler<PharmacyApproved>, GrantPharmacyOwnerRole>();
        services.AddValidatorsFromAssemblyContaining<IdentityModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        api.MapAuthEndpoints();
        api.MapMeEndpoints();
        api.MapHealthProfile();
        api.MapPrivacy();
        api.MapAdminUsers();
    }
}

public sealed class IdentityOptions
{
    public const string Section = "Identity";
    /// <summary>Server-side secret mixed into OTP hashes (base64, ≥ 32 bytes).</summary>
    public string OtpPepper { get; set; } = "";
    public int OtpTtlMinutes { get; set; } = 5;
    public int OtpMaxAttempts { get; set; } = 5;
    public int OtpResendSeconds { get; set; } = 60;
    public int OtpMaxPerHour { get; set; } = 5;
    /// <summary>Fixed code for Development/Testing only; ignored in any other environment.</summary>
    public string? DevFixedCode { get; set; }
    public string BrandName { get; set; } = "{{BRAND_NAME}}";
}
