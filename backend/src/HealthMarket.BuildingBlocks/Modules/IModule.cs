using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.BuildingBlocks.Modules;

/// <summary>
/// A bounded module of the modular monolith. Each module registers its own services and maps
/// its own endpoints; the host wires the list together and nothing else.
/// </summary>
public interface IModule
{
    string Name { get; }

    void AddServices(IServiceCollection services, IConfiguration configuration);

    void MapEndpoints(IEndpointRouteBuilder api);
}
