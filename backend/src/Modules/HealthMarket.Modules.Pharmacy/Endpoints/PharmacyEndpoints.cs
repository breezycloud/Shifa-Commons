using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthMarket.Modules.Pharmacy.Endpoints;

public sealed record NearbyQuery(double Lat, double Lng, int? RadiusM);
public sealed record PharmacyCard(Guid Id, string Name, string? Area, string AddressLine, bool IsOpen24h, decimal Rating,
                                  int RatingCount, double Lat, double Lng, double DistanceKm);

public sealed record PharmacyApplication(
    string Name, string CacNumber, string PcnPremisesLicence, string SuperintendentName, string SuperintendentPcnNo,
    string Phone, string AddressLine, string? Area, double Lat, double Lng, bool IsOpen24h);

public sealed record ListingUpsert(long PriceKobo, int StockQty, DateOnly? ExpiresOn);
public sealed record BulkListing(Guid ProductId, long PriceKobo, int StockQty, DateOnly? ExpiresOn);
public sealed record ListingDto(Guid ProductId, string ProductName, long PriceKobo, int StockQty, DateOnly? ExpiresOn, DateTimeOffset UpdatedAt);
public sealed record AdminPharmacyRow(Guid Id, string Name, string Status, string PcnPremisesLicence, string SuperintendentPcnNo,
                                      string Area, DateTimeOffset CreatedAt, string CacNumber, string SuperintendentName, string PhoneE164,
                                      string AddressLine, bool IsOpen24h, double Lat, double Lng, string? ReviewReason, string? PayoutSummary);
internal sealed record ApplicantRow(Guid OwnerUserId, string Name);
public sealed record ApprovePharmacy(string? GatewaySubaccount);
/// <param name="Roles">This user's roles here (pharmacy_owner, pharmacist, pharmacy_staff), from their current token.
/// Empty for an application still under review.</param>
public sealed record MyPharmacy(Guid Id, string Name, string? Area, string Status, bool IsOpen24h, bool IsApplicant, string[] Roles);
public sealed record CatalogueItem(Guid ProductId, string Name, string? PackSize, bool RxRequired, bool Listed);
public sealed record SuspendPharmacy(string Reason);

internal sealed class NearbyValidator : AbstractValidator<NearbyQuery>
{
    public NearbyValidator()
    {
        RuleFor(x => x.Lat).Latitude();
        RuleFor(x => x.Lng).Longitude();
        RuleFor(x => x.RadiusM).InclusiveBetween(500, 30_000).When(x => x.RadiusM is not null);
    }
}

internal sealed class ApplicationValidator : AbstractValidator<PharmacyApplication>
{
    public ApplicationValidator(Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment)
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.CacNumber).NotEmpty().Matches(@"^(RC|BN)\d{5,8}$").WithMessage("Use the CAC number, e.g. RC1234567.");
        RuleFor(x => x.PcnPremisesLicence).NotEmpty().MaximumLength(40);
        RuleFor(x => x.SuperintendentName).NotEmpty().MaximumLength(120);
        RuleFor(x => x.SuperintendentPcnNo).NotEmpty().MaximumLength(40);
        RuleFor(x => x.Phone).MobilePhone(deployment.Value.AllowInternationalPhones);
        RuleFor(x => x.AddressLine).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Lat).Latitude();
        RuleFor(x => x.Lng).Longitude();
    }
}

internal sealed class ListingValidator : AbstractValidator<ListingUpsert>
{
    public ListingValidator()
    {
        RuleFor(x => x.PriceKobo).GreaterThan(0).LessThan(100_000_000_00);
        RuleFor(x => x.StockQty).InclusiveBetween(0, 1_000_000);
    }
}

internal sealed class BulkValidator : AbstractValidator<BulkListing[]>
{
    public BulkValidator()
    {
        RuleFor(x => x).NotEmpty().Must(x => x.Length <= 1000).WithMessage("Send at most 1000 listings per request.")
            .Must(x => x.Select(l => l.ProductId).Distinct().Count() == x.Length).WithMessage("Each product may appear once.");
        RuleForEach(x => x).ChildRules(l =>
        {
            l.RuleFor(i => i.PriceKobo).GreaterThan(0);
            l.RuleFor(i => i.StockQty).InclusiveBetween(0, 1_000_000);
        });
    }
}

internal static class PharmacyEndpoints
{
    public static void MapPublicPharmacyEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/pharmacies").WithTags(Tags.Pharmacies).AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Search);

        g.MapGet("/nearby", async ([AsParameters] NearbyQuery q, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<PharmacyCard>(new CommandDefinition("""
                WITH me AS (SELECT ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography AS pt)
                SELECT p.id, p.name, p.area, p.address_line, p.is_open_24h, p.rating_avg AS rating, p.rating_count,
                       ST_Y(p.location::geometry) AS lat, ST_X(p.location::geometry) AS lng,
                       round((ST_Distance(p.location, me.pt) / 1000)::numeric, 1)::float8 AS distance_km
                FROM pharmacy.pharmacy p CROSS JOIN me
                WHERE p.status = 'active' AND ST_DWithin(p.location, me.pt, @radius)
                ORDER BY p.location <-> me.pt
                LIMIT 30
                """, new { q.Lat, q.Lng, radius = q.RadiusM ?? 10_000 }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).Validate<NearbyQuery>();

        g.MapGet("/{id:guid}", async Task<Results<Ok<PharmacyCard>, NotFound>> (Guid id, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var p = await conn.QuerySingleOrDefaultAsync<PharmacyCard>(new CommandDefinition("""
                SELECT id, name, area, address_line, is_open_24h, rating_avg AS rating, rating_count,
                       ST_Y(location::geometry) AS lat, ST_X(location::geometry) AS lng, 0::float8 AS distance_km
                FROM pharmacy.pharmacy WHERE id = @id AND status = 'active'
                """, new { id }, cancellationToken: ct));
            return p is null ? TypedResults.NotFound() : TypedResults.Ok(p);
        });
    }

    private static async Task<Guid?> OwnerOf(ICurrentUser me, HttpContext http, IDbConnectionFactory db, CancellationToken ct)
    {
        var id = Guid.Parse((string)http.Request.RouteValues["pharmacyId"]!);
        await using var conn = await db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT id FROM pharmacy.pharmacy WHERE id = @id AND owner_user_id = @me", new { id, me = me.Id }, cancellationToken: ct));
    }

    private static readonly VendorPayoutHooks PayoutHooks = new(OwnerOf,
        async (conn, id, ct) => await conn.QuerySingleOrDefaultAsync<(string, Guid)?>(new CommandDefinition("SELECT name, owner_user_id FROM pharmacy.pharmacy WHERE id = @id", new { id }, cancellationToken: ct)),
        (conn, tx, id, code, ct) => conn.ExecuteAsync(new CommandDefinition("UPDATE pharmacy.pharmacy SET gateway_subaccount = @code WHERE id = @id", new { id, code }, tx, cancellationToken: ct)));

    private static async Task<(Guid ApplicantUserId, string Name)?> Transition(System.Data.IDbConnection conn, System.Data.IDbTransaction tx, Guid id,
        string toStatus, string[] fromStatuses, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<ApplicantRow>(new CommandDefinition(
            "UPDATE pharmacy.pharmacy SET status = @toStatus WHERE id = @id AND status = ANY(@fromStatuses) RETURNING owner_user_id, name",
            new { id, toStatus, fromStatuses }, tx, cancellationToken: ct));
        return row is null ? null : (row.OwnerUserId, row.Name);
    }

    public static void MapPartnerPharmacyEndpoints(this IEndpointRouteBuilder api)
    {
        var apply = api.MapGroup("/partner/pharmacies").WithTags(Tags.Partner).RequireAuthorization(Policies.Customer);

        apply.MapPost("/", async Task<Results<Created<Guid>, ProblemHttpResult>> (
            PharmacyApplication req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            try
            {
                var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                    INSERT INTO pharmacy.pharmacy (name, cac_number, pcn_premises_licence, superintendent_name, superintendent_pcn_no,
                        phone_e164, address_line, area, location, is_open_24h, owner_user_id, region_id)
                    VALUES (@Name, @CacNumber, @PcnPremisesLicence, @SuperintendentName, @SuperintendentPcnNo, @Phone, @AddressLine, @Area,
                        ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography, @IsOpen24h, @owner,
                        (SELECT id FROM geo.region WHERE kind = 'city' AND is_live
                         ORDER BY centre <-> ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography LIMIT 1))
                    RETURNING id
                    """, new
                {
                    req.Name, req.CacNumber, req.PcnPremisesLicence, req.SuperintendentName, req.SuperintendentPcnNo,
                    req.Phone, req.AddressLine, req.Area, req.Lat, req.Lng, req.IsOpen24h, owner = me.Id
                }, cancellationToken: ct));
                return TypedResults.Created($"/api/v1/partner/pharmacies/{id}", id);
            }
            catch (PostgresException ex) when (ex.IsUniqueViolation())
            {
                return Error.Conflict("pcn_licence_exists", "A pharmacy with this PCN premises licence is already registered.").ToProblem();
            }
        }).Validate<PharmacyApplication>().WithSummary("Apply to list a pharmacy. An admin verifies licences before it goes live");

        apply.MapGet("/mine", async (ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<(Guid Id, string Name, string? Area, string Status, bool IsOpen24h, Guid? OwnerUserId)>(new CommandDefinition("""
                SELECT id, name, area, status, is_open_24h, owner_user_id FROM pharmacy.pharmacy
                WHERE id = ANY(@ids) OR owner_user_id = @me
                ORDER BY name
                """, new { ids = me.PartnerIds(PartnerKinds.Pharmacy).ToArray(), me = me.Id }, cancellationToken: ct));
            string[] known = [Roles.PharmacyOwner, Roles.Pharmacist, Roles.PharmacyStaff];
            return TypedResults.Ok(rows.Select(r => new MyPharmacy(r.Id, r.Name, r.Area, r.Status, r.IsOpen24h, r.OwnerUserId == me.Id,
                known.Where(role => me.HasPartnerRole(PartnerKinds.Pharmacy, r.Id, role)).ToArray())).ToList());
        }).WithSummary("Pharmacies you work at or applied for. After approval, refresh your token to pick up the new role");

        // Licences and CAC certificate for the verification review: only the person who applied (the owner) can send or see them.
        api.MapApplicantDocuments(ApplicantDocumentKinds.Pharmacy, "/partner/pharmacies/{pharmacyId:guid}", OwnerOf);
        api.MapApplicationResubmit(ApplicantDocumentKinds.Pharmacy, "/partner/pharmacies/{pharmacyId:guid}", OwnerOf, Transition);
        api.MapVendorPayouts(ApplicantDocumentKinds.Pharmacy, "/partner/pharmacies/{pharmacyId:guid}", PayoutHooks);

        // The application as sent, and a way to fix it while it is waiting or has been sent back.
        var application = api.MapGroup("/partner/pharmacies/{pharmacyId:guid}/application").WithTags(Tags.Partner)
            .RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        application.MapGet("/", async (HttpContext http, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (await OwnerOf(me, http, db, ct) is not { } id) return Results.NotFound();
            await using var conn = await db.OpenAsync(ct);
            return Results.Ok(await conn.QuerySingleAsync<PharmacyApplication>(new CommandDefinition("""
                SELECT name, cac_number, pcn_premises_licence, superintendent_name, superintendent_pcn_no, phone_e164 AS phone, address_line, area,
                       ST_Y(location::geometry) AS lat, ST_X(location::geometry) AS lng, is_open_24h
                FROM pharmacy.pharmacy WHERE id = @id
                """, new { id }, cancellationToken: ct)));
        }).WithSummary("The application as it was sent");
        application.MapPut("/", async (PharmacyApplication req, HttpContext http, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (await OwnerOf(me, http, db, ct) is not { } id) return Results.NotFound();
            await using var conn = await db.OpenAsync(ct);
            try
            {
                var n = await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE pharmacy.pharmacy
                    SET name = @Name, cac_number = @CacNumber, pcn_premises_licence = @PcnPremisesLicence, superintendent_name = @SuperintendentName,
                        superintendent_pcn_no = @SuperintendentPcnNo, phone_e164 = @Phone, address_line = @AddressLine, area = @Area,
                        location = ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography, is_open_24h = @IsOpen24h
                    WHERE id = @id AND status IN ('pending', 'needs_changes')
                    """, new { id, req.Name, req.CacNumber, req.PcnPremisesLicence, req.SuperintendentName, req.SuperintendentPcnNo, req.Phone, req.AddressLine, req.Area, req.Lat, req.Lng, req.IsOpen24h }, cancellationToken: ct));
                return n == 0 ? Error.Conflict("not_editable", "The application can only be changed while it is waiting for review or has been sent back.").ToProblem() : Results.NoContent();
            }
            catch (PostgresException ex) when (ex.IsUniqueViolation())
            {
                return Error.Conflict("pcn_licence_exists", "A pharmacy with this PCN premises licence is already registered.").ToProblem();
            }
        }).Validate<PharmacyApplication>().WithSummary("Correct the application while it is waiting for review or has been sent back");

        var g = api.MapGroup("/partner/pharmacies/{pharmacyId:guid}").WithTags(Tags.Partner)
            .RequireAuthorization(Policies.PharmacyStaff)
            .AddEndpointFilter(async (ctx, next) =>
            {
                var me = ctx.HttpContext.RequestServices.GetRequiredService<ICurrentUser>();
                var pharmacyId = Guid.Parse((string)ctx.HttpContext.Request.RouteValues["pharmacyId"]!);
                return me.ActsFor(PartnerKinds.Pharmacy, pharmacyId) ? await next(ctx) : TypedResults.Forbid();
            });

        g.MapGet("/listings", async (Guid pharmacyId, string? q, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<ListingDto>(new CommandDefinition("""
                SELECT l.product_id, coalesce(p.brand_name, p.generic_name) || coalesce(' ' || p.strength, '') AS product_name,
                       l.price_kobo, l.stock_qty, l.expires_on, l.updated_at
                FROM pharmacy.listing l JOIN catalogue.product p ON p.id = l.product_id
                WHERE l.pharmacy_id = @pharmacyId AND (@q::text IS NULL OR p.search_text % lower(@q))
                ORDER BY product_name
                LIMIT 500
                """, new { pharmacyId, q }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        });

        g.MapGet("/catalogue", async (Guid pharmacyId, string? q, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<CatalogueItem>(new CommandDefinition("""
                SELECT p.id AS product_id, coalesce(p.brand_name, p.generic_name) || coalesce(' ' || p.strength, '') AS name, p.pack_size, p.rx_required,
                       EXISTS (SELECT 1 FROM pharmacy.listing l WHERE l.pharmacy_id = @pharmacyId AND l.product_id = p.id) AS listed
                FROM catalogue.product p
                WHERE p.is_active AND (@q::text IS NULL OR p.search_text % lower(@q) OR p.search_text LIKE '%' || lower(@q) || '%')
                ORDER BY name
                LIMIT 50
                """, new { pharmacyId, q = string.IsNullOrWhiteSpace(q) ? null : q.Trim() }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).WithSummary("Search the whole product catalogue to add items to your stock list");

        g.MapPut("/listings/{productId:guid}", async Task<Results<NoContent, ProblemHttpResult>> (
            Guid pharmacyId, Guid productId, ListingUpsert req, IProductCatalogue catalogue, IDbConnectionFactory db, CancellationToken ct) =>
        {
            var products = await catalogue.GetAsync([productId], ct);
            if (!products.TryGetValue(productId, out var p) || !p.IsActive)
                return Error.NotFound("product_not_found", "That product is not in the catalogue.").ToProblem();

            await using var conn = await db.OpenAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition(Sql.UpsertListing,
                new { pharmacyId, productIds = new[] { productId }, prices = new[] { req.PriceKobo }, stocks = new[] { req.StockQty },
                      expiries = new DateOnly?[] { req.ExpiresOn } }, cancellationToken: ct));
            return TypedResults.NoContent();
        }).Validate<ListingUpsert>();

        g.MapPost("/listings/bulk", async Task<Results<Ok<int>, ProblemHttpResult>> (
            Guid pharmacyId, BulkListing[] req, IProductCatalogue catalogue, IDbConnectionFactory db, CancellationToken ct) =>
        {
            var known = await catalogue.GetAsync(req.Select(r => r.ProductId).ToArray(), ct);
            var unknown = req.Where(r => !known.ContainsKey(r.ProductId)).Select(r => r.ProductId).ToList();
            if (unknown.Count > 0)
                return Error.Validation("unknown_products", $"{unknown.Count} product id(s) are not in the catalogue, e.g. {unknown[0]}.").ToProblem();

            await using var conn = await db.OpenAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(Sql.UpsertListing, new
            {
                pharmacyId,
                productIds = req.Select(r => r.ProductId).ToArray(),
                prices = req.Select(r => r.PriceKobo).ToArray(),
                stocks = req.Select(r => r.StockQty).ToArray(),
                expiries = req.Select(r => r.ExpiresOn).ToArray()
            }, cancellationToken: ct));
            return TypedResults.Ok(n);
        }).Validate<BulkListing[]>().WithSummary("Upsert up to 1000 listings in one statement");
    }

    public static void MapAdminPharmacyEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/admin/pharmacies").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);
        api.MapApplicationReviewAdmin(ApplicantDocumentKinds.Pharmacy, "/admin/pharmacies", Transition);
        api.MapVendorPayoutAdmin(ApplicantDocumentKinds.Pharmacy, "/admin/pharmacies", PayoutHooks);

        g.MapGet("/", async (string? status, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<AdminPharmacyRow>(new CommandDefinition($"""
                SELECT id, name, status, pcn_premises_licence, superintendent_pcn_no, coalesce(area, '') AS area, created_at,
                       cac_number, superintendent_name, phone_e164, address_line, is_open_24h,
                       ST_Y(location::geometry) AS lat, ST_X(location::geometry) AS lng,
                       (SELECT r.reason FROM platform.application_review r WHERE r.owner_kind = 'pharmacy' AND r.owner_id = pharmacy.pharmacy.id
                        ORDER BY r.created_at DESC, r.id DESC LIMIT 1) AS review_reason,
                       {VendorPayouts.SummarySql("pharmacy", "pharmacy.pharmacy.id")} AS payout_summary
                FROM pharmacy.pharmacy WHERE status = coalesce(@status, 'pending')
                ORDER BY created_at LIMIT 200
                """, new { status }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).WithSummary("Verification queue (default: pending applications, oldest first)");

        g.MapPost("/{id:guid}/approve", async Task<Results<NoContent, ProblemHttpResult>> (
            Guid id, ApprovePharmacy req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var applicant = await conn.QuerySingleOrDefaultAsync<ApplicantRow>(new CommandDefinition("""
                UPDATE pharmacy.pharmacy
                SET status = 'active', approved_at = now(), approved_by = @adminId,
                    gateway_subaccount = coalesce(@GatewaySubaccount, gateway_subaccount)
                WHERE id = @id AND status IN ('pending', 'needs_changes', 'suspended')
                RETURNING owner_user_id, name
                """, new { id, adminId = me.Id, req.GatewaySubaccount }, tx, cancellationToken: ct));
            if (applicant is null) return Error.Conflict("not_pending", "Only pending or suspended pharmacies can be approved.").ToProblem();
            var owner = applicant.OwnerUserId;
            await ApplicationReviews.RecordAsync(conn, tx, ApplicantDocumentKinds.Pharmacy, id, "approved", null, [], me.Id, ct);
            await outbox.EnqueueAsync(conn, tx, new ApplicationReviewed(ApplicantDocumentKinds.Pharmacy, id, owner, applicant.Name, "approved", null), ct);

            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "pharmacy.approve", "pharmacy", id.ToString(), After: req), ct);
            await outbox.EnqueueAsync(conn, tx, new PharmacyApproved(id, owner), ct);
            await tx.CommitAsync(ct);
            return TypedResults.NoContent();
        }).WithSummary("Approve after verifying CAC, PCN premises licence and superintendent pharmacist");

        g.MapPost("/{id:guid}/suspend", async Task<Results<NoContent, NotFound>> (
            Guid id, SuspendPharmacy req, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE pharmacy.pharmacy SET status = 'suspended' WHERE id = @id AND status = 'active'", new { id }, tx, cancellationToken: ct));
            if (n == 0) return TypedResults.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "pharmacy.suspend", "pharmacy", id.ToString(), After: req), ct);
            await tx.CommitAsync(ct);
            return TypedResults.NoContent();
        });
    }

    private static class Sql
    {
        public const string UpsertListing = """
            INSERT INTO pharmacy.listing (pharmacy_id, product_id, price_kobo, stock_qty, expires_on)
            SELECT @pharmacyId, x.product_id, x.price, x.stock, x.expires
            FROM unnest(@productIds::uuid[], @prices::bigint[], @stocks::int[], @expiries::date[]) AS x(product_id, price, stock, expires)
            ON CONFLICT (pharmacy_id, product_id) DO UPDATE
            SET price_kobo = EXCLUDED.price_kobo, stock_qty = EXCLUDED.stock_qty, expires_on = EXCLUDED.expires_on, updated_at = now()
            """;
    }
}
