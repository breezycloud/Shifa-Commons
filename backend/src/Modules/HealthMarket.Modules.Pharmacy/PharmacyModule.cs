using FluentValidation;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.Contracts;
using HealthMarket.Modules.Pharmacy.Endpoints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.Modules.Pharmacy;

public sealed class PharmacyModule : IModule
{
    public string Name => "pharmacy";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IPharmacyDirectory, PharmacyDirectory>();
        services.AddScoped<IStockReservations, StockReservations>();
        services.AddScoped<HealthMarket.BuildingBlocks.Messaging.IIntegrationEventHandler<OrderRated>, CountPharmacyRating>();
        services.AddValidatorsFromAssemblyContaining<PharmacyModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        api.MapPublicPharmacyEndpoints();
        api.MapPartnerPharmacyEndpoints();
        api.MapAdminPharmacyEndpoints();
        api.MapStaffEndpoints();
    }
}
