using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.Modules.Catalogue;

public sealed class CatalogueModule : IModule
{
    public string Name => "catalogue";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IProductCatalogue, ProductCatalogue>();
        services.AddValidatorsFromAssemblyContaining<CatalogueModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/").WithTags(Tags.Catalogue).AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Search);

        g.MapGet("/products/search", Search).Validate<SearchQuery>()
            .WithSummary("Typo-tolerant search, limited to products in stock near the given point")
            .CacheOutput(p => p.Expire(TimeSpan.FromSeconds(30)).SetVaryByQuery("*"));
        g.MapGet("/products/popular", Popular).Validate<PopularQuery>()
            .WithSummary("Over-the-counter products in stock near the point, those stocked by most pharmacies first (the Home carousel)")
            .CacheOutput(p => p.Expire(TimeSpan.FromSeconds(60)).SetVaryByQuery("*"));
        g.MapGet("/products/{id:guid}", GetProduct);
        g.MapGet("/products/{id:guid}/offers", GetOffers).Validate<OffersQuery>()
            .WithSummary("Pharmacies near the point that stock this product, cheapest first");
        g.MapGet("/categories", Categories).CacheOutput(p => p.Expire(TimeSpan.FromMinutes(10)));
    }

    public sealed record SearchQuery(string Q, double Lat, double Lng, int? RadiusM, int? Limit);
    public sealed record PopularQuery(double Lat, double Lng, int? RadiusM, int? Limit);
    public sealed record OffersQuery(double Lat, double Lng, int? RadiusM);

    public sealed record SearchHit(Guid ProductId, string Name, string? Strength, string? PackSize, bool RxRequired,
                                   long MinPriceKobo, long MaxPriceKobo, int PharmacyCount, double NearestKm);

    public sealed record ProductDto(Guid Id, string GenericName, string? BrandName, string? Strength, string? DosageForm,
                                    string? PackSize, string? Description, string? NafdacNo, bool RxRequired, bool ColdChain,
                                    string? ImageUrl, string? Category);

    public sealed record Offer(Guid PharmacyId, string PharmacyName, string? Area, bool IsOpen24h, decimal Rating,
                               long PriceKobo, int StockQty, double DistanceKm);

    public sealed record CategoryDto(short Id, string Slug, string Name, short? ParentId);

    internal sealed class SearchValidator : AbstractValidator<SearchQuery>
    {
        public SearchValidator()
        {
            RuleFor(x => x.Q).NotEmpty().MinimumLength(2).MaximumLength(80);
            RuleFor(x => x.Lat).Latitude();
            RuleFor(x => x.Lng).Longitude();
            RuleFor(x => x.RadiusM).InclusiveBetween(500, 30_000).When(x => x.RadiusM is not null);
            RuleFor(x => x.Limit).InclusiveBetween(1, 50).When(x => x.Limit is not null);
        }
    }

    internal sealed class PopularValidator : AbstractValidator<PopularQuery>
    {
        public PopularValidator()
        {
            RuleFor(x => x.Lat).Latitude();
            RuleFor(x => x.Lng).Longitude();
            RuleFor(x => x.RadiusM).InclusiveBetween(500, 30_000).When(x => x.RadiusM is not null);
            RuleFor(x => x.Limit).InclusiveBetween(1, 20).When(x => x.Limit is not null);
        }
    }

    internal sealed class OffersValidator : AbstractValidator<OffersQuery>
    {
        public OffersValidator()
        {
            RuleFor(x => x.Lat).Latitude();
            RuleFor(x => x.Lng).Longitude();
            RuleFor(x => x.RadiusM).InclusiveBetween(500, 30_000).When(x => x.RadiusM is not null);
        }
    }

    // Read model (ADR-002): this query joins pharmacy.* read-only for speed. Writes stay in the owning module.
    private static async Task<Ok<IReadOnlyList<SearchHit>>> Search([AsParameters] SearchQuery q, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<SearchHit>(new CommandDefinition(Sql.Search, new
        {
            q = q.Q.Trim().ToLowerInvariant(),
            q.Lat, q.Lng,
            radius = q.RadiusM ?? 7_000,
            limit = q.Limit ?? 20
        }, cancellationToken: ct));
        return TypedResults.Ok<IReadOnlyList<SearchHit>>(rows.AsList());
    }

    private static async Task<Ok<IReadOnlyList<SearchHit>>> Popular([AsParameters] PopularQuery q, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<SearchHit>(new CommandDefinition(Sql.Popular, new
        {
            q.Lat, q.Lng,
            radius = q.RadiusM ?? 7_000,
            limit = q.Limit ?? 8
        }, cancellationToken: ct));
        return TypedResults.Ok<IReadOnlyList<SearchHit>>(rows.AsList());
    }

    private static async Task<Results<Ok<ProductDto>, NotFound>> GetProduct(Guid id, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var p = await conn.QuerySingleOrDefaultAsync<ProductDto>(new CommandDefinition("""
            SELECT p.id, p.generic_name, p.brand_name, p.strength, p.dosage_form, p.pack_size, p.description, p.nafdac_no,
                   p.rx_required, p.cold_chain, p.image_url, c.name AS category
            FROM catalogue.product p LEFT JOIN catalogue.category c ON c.id = p.category_id
            WHERE p.id = @id AND p.is_active
            """, new { id }, cancellationToken: ct));
        return p is null ? TypedResults.NotFound() : TypedResults.Ok(p);
    }

    private static async Task<Ok<IReadOnlyList<Offer>>> GetOffers(Guid id, [AsParameters] OffersQuery q, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<Offer>(new CommandDefinition(Sql.Offers,
            new { id, q.Lat, q.Lng, radius = q.RadiusM ?? 10_000 }, cancellationToken: ct));
        return TypedResults.Ok<IReadOnlyList<Offer>>(rows.AsList());
    }

    private static async Task<Ok<IReadOnlyList<CategoryDto>>> Categories(IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<CategoryDto>(new CommandDefinition(
            "SELECT id, slug, name, parent_id FROM catalogue.category ORDER BY sort, name", cancellationToken: ct));
        return TypedResults.Ok<IReadOnlyList<CategoryDto>>(rows.AsList());
    }
}

internal sealed class ProductCatalogue(IDbConnectionFactory db) : IProductCatalogue
{
    public async Task<IReadOnlyDictionary<Guid, ProductSummary>> GetAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<ProductSummary>(new CommandDefinition("""
            SELECT id, coalesce(brand_name, generic_name) || coalesce(' ' || strength, '') AS name, rx_required, cold_chain, is_active
            FROM catalogue.product WHERE id = ANY(@ids)
            """, new { ids = productIds.ToArray() }, cancellationToken: ct));
        return rows.ToDictionary(r => r.Id);
    }
}

internal static class Sql
{
    // 1) trigram candidates (GIN index), 2) in-stock listings (partial covering index),
    // 3) active pharmacies within radius (GiST index). Similarity threshold is pg_trgm's default 0.3.
    public const string Search = """
        WITH me AS (SELECT ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography AS pt),
        hits AS (
            SELECT p.id, p.generic_name, p.brand_name, p.strength, p.pack_size, p.rx_required,
                   greatest(similarity(p.search_text, @q), word_similarity(@q, p.search_text)) AS score
            FROM catalogue.product p
            WHERE p.is_active AND (p.search_text % @q OR @q <% p.search_text)
            ORDER BY score DESC
            LIMIT 100
        )
        SELECT h.id                                         AS product_id,
               coalesce(h.brand_name, h.generic_name)        AS name,
               h.strength, h.pack_size, h.rx_required,
               min(l.price_kobo)                             AS min_price_kobo,
               max(l.price_kobo)                             AS max_price_kobo,
               count(*)::int                                 AS pharmacy_count,
               round((min(ST_Distance(ph.location, me.pt)) / 1000)::numeric, 1)::float8 AS nearest_km
        FROM hits h
        JOIN pharmacy.listing  l  ON l.product_id = h.id AND l.stock_qty > 0
        JOIN pharmacy.pharmacy ph ON ph.id = l.pharmacy_id AND ph.status = 'active'
        CROSS JOIN me
        WHERE ST_DWithin(ph.location, me.pt, @radius)
        GROUP BY h.id, h.generic_name, h.brand_name, h.strength, h.pack_size, h.rx_required, h.score
        ORDER BY h.score DESC, nearest_km
        LIMIT @limit
        """;

    public const string Popular = """
        WITH me AS (SELECT ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography AS pt)
        SELECT p.id                                          AS product_id,
               coalesce(p.brand_name, p.generic_name)        AS name,
               p.strength, p.pack_size, p.rx_required,
               min(l.price_kobo)                             AS min_price_kobo,
               max(l.price_kobo)                             AS max_price_kobo,
               count(*)::int                                 AS pharmacy_count,
               round((min(ST_Distance(ph.location, me.pt)) / 1000)::numeric, 1)::float8 AS nearest_km
        FROM pharmacy.listing l
        JOIN catalogue.product p ON p.id = l.product_id AND p.is_active AND NOT p.rx_required
        JOIN pharmacy.pharmacy ph ON ph.id = l.pharmacy_id AND ph.status = 'active'
        CROSS JOIN me
        WHERE l.stock_qty > 0 AND ST_DWithin(ph.location, me.pt, @radius)
        GROUP BY p.id, p.generic_name, p.brand_name, p.strength, p.pack_size, p.rx_required
        ORDER BY pharmacy_count DESC, nearest_km, name
        LIMIT @limit
        """;

    public const string Offers = """
        WITH me AS (SELECT ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography AS pt)
        SELECT ph.id AS pharmacy_id, ph.name AS pharmacy_name, ph.area, ph.is_open_24h, ph.rating_avg AS rating,
               l.price_kobo, l.stock_qty,
               round((ST_Distance(ph.location, me.pt) / 1000)::numeric, 1)::float8 AS distance_km
        FROM pharmacy.listing l
        JOIN pharmacy.pharmacy ph ON ph.id = l.pharmacy_id AND ph.status = 'active'
        CROSS JOIN me
        WHERE l.product_id = @id AND l.stock_qty > 0 AND ST_DWithin(ph.location, me.pt, @radius)
        ORDER BY l.price_kobo, distance_km
        LIMIT 20
        """;
}
