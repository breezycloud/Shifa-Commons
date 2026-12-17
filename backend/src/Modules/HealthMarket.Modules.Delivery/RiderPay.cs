using System.Data;
using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HealthMarket.Modules.Delivery;

/// <summary>What riders earn, as a share of the delivery fee the customer paid for the job.</summary>
public sealed class DeliveryPayOptions
{
    public const string Section = "Delivery:Pay";

    /// <summary>Share of the fee a rider earns for a completed delivery.</summary>
    public int RiderSharePercent { get; set; } = 100;

    /// <summary>Share of the fee a rider earns when they report a failed delivery (the customer is refunded in full, so the platform carries it).</summary>
    public int FailedTripSharePercent { get; set; } = 50;

    /// <summary>Rounded down to the kobo.</summary>
    public static long Share(long feeKobo, int percent) => feeKobo * percent / 100;
}

public sealed record RiderEarningLine(Guid Id, DateTimeOffset At, string Kind, long AmountKobo, Guid OrderId);
public sealed record RiderPayoutLine(Guid Id, DateTimeOffset At, long AmountKobo, string Reference);

/// <param name="BalanceKobo">Earned and not yet paid out.</param>
/// <param name="RangeEarnedKobo">Earned inside the requested dates (default: the last 30 days, Abuja time).</param>
public sealed record RiderEarningsView(long BalanceKobo, long EarnedKobo, long PaidKobo, long RangeEarnedKobo, int RangeDeliveries,
                                       IReadOnlyList<RiderEarningLine> Entries, IReadOnlyList<RiderPayoutLine> Payouts);

public sealed record RiderBalanceRow(Guid UserId, string? FullName, string? PhoneE164, string Status, long BalanceKobo, long EarnedKobo, long PaidKobo,
                                     DateTimeOffset? LastPayoutAt);

/// <param name="AmountKobo">Null pays the whole balance.</param>
/// <param name="RecipientCode">Paystack recipient (RCP_…). Saved on the rider when set; otherwise the one already saved is used.</param>
public sealed record RecordPayout(long? AmountKobo, string Reference, string? Note, string? RecipientCode = null);

internal sealed class RecordPayoutValidator : AbstractValidator<RecordPayout>
{
    public RecordPayoutValidator()
    {
        RuleFor(x => x.AmountKobo).GreaterThan(0).When(x => x.AmountKobo is not null);
        RuleFor(x => x.Reference).NotEmpty().Length(3, 80);
        RuleFor(x => x.Note).MaximumLength(300);
        RuleFor(x => x.RecipientCode).Matches("^RCP_[A-Za-z0-9]{1,40}$")
            .When(x => !string.IsNullOrWhiteSpace(x.RecipientCode));
    }
}

internal static class RiderEarnings
{
    /// <summary>Writes an earning in the caller's transaction and tells Payments to mirror it in the ledger.</summary>
    public static async Task CreditAsync(IDbConnection conn, IDbTransaction tx, IOutbox outbox, Guid riderId, Guid jobId, string kind, long amountKobo, CancellationToken ct)
    {
        if (amountKobo <= 0) return;
        var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition(
            "INSERT INTO delivery.rider_earning (rider_id, job_id, kind, amount_kobo) VALUES (@riderId, @jobId, @kind, @amountKobo) RETURNING id",
            new { riderId, jobId, kind, amountKobo }, tx, cancellationToken: ct));
        await outbox.EnqueueAsync(conn, tx, new RiderEarned(id, riderId, jobId, kind, amountKobo), ct);
    }

    /// <summary>Available to pay out: earnings minus payouts that are not failed. A processing or pending payout still holds its amount.</summary>
    public const string BalanceSql = """
        SELECT (coalesce((SELECT sum(amount_kobo) FROM delivery.rider_earning WHERE rider_id = @riderId), 0)
              - coalesce((SELECT sum(amount_kobo) FROM delivery.rider_payout WHERE rider_id = @riderId AND status <> 'failed'), 0))::bigint
        """;
}

internal static class RiderPayEndpoints
{
    public static void MapRiderSide(RouteGroupBuilder rider)
    {
        rider.MapGet("/earnings", async (DateOnly? from, DateOnly? to, ICurrentUser me, IDbConnectionFactory db, TimeProvider clock,
            IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, CancellationToken ct) =>
        {
            var tz = deployment.Value.ResolveTimeZone();
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), tz).DateTime);
            var start = from ?? today.AddDays(-29);
            var end = to ?? today;
            DateTimeOffset At(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), tz.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue)));
            var (fromUtc, toUtc) = (At(start).ToUniversalTime(), At(end.AddDays(1)).ToUniversalTime());

            await using var conn = await db.OpenAsync(ct);
            var totals = await conn.QuerySingleAsync<(long Earned, long Paid, long Committed, long InRange, int Deliveries)>(new CommandDefinition("""
                SELECT coalesce(sum(amount_kobo), 0)::bigint AS earned,
                       (SELECT coalesce(sum(amount_kobo) FILTER (WHERE status = 'paid'), 0) FROM delivery.rider_payout WHERE rider_id = @me)::bigint AS paid,
                       (SELECT coalesce(sum(amount_kobo) FILTER (WHERE status <> 'failed'), 0) FROM delivery.rider_payout WHERE rider_id = @me)::bigint AS committed,
                       coalesce(sum(amount_kobo) FILTER (WHERE created_at >= @fromUtc AND created_at < @toUtc), 0)::bigint AS in_range,
                       (count(*) FILTER (WHERE kind = 'delivery' AND created_at >= @fromUtc AND created_at < @toUtc))::int AS deliveries
                FROM delivery.rider_earning WHERE rider_id = @me
                """, new { me = me.Id, fromUtc, toUtc }, cancellationToken: ct));
            var entries = await conn.QueryAsync<RiderEarningLine>(new CommandDefinition("""
                SELECT e.id, e.created_at AS at, e.kind, e.amount_kobo, j.order_id
                FROM delivery.rider_earning e JOIN delivery.job j ON j.id = e.job_id
                WHERE e.rider_id = @me AND e.created_at >= @fromUtc AND e.created_at < @toUtc
                ORDER BY e.created_at DESC LIMIT 200
                """, new { me = me.Id, fromUtc, toUtc }, cancellationToken: ct));
            var payouts = await conn.QueryAsync<RiderPayoutLine>(new CommandDefinition(
                "SELECT id, created_at AS at, amount_kobo, reference FROM delivery.rider_payout WHERE rider_id = @me AND status = 'paid' ORDER BY created_at DESC LIMIT 30",
                new { me = me.Id }, cancellationToken: ct));
            return Results.Ok(new RiderEarningsView(totals.Earned - totals.Committed, totals.Earned, totals.Paid, totals.InRange, totals.Deliveries, entries.AsList(), payouts.AsList()));
        }).WithSummary("What you have earned, what you are owed, and your payouts. Earnings are in naira kobo and already your share of the fee");
    }

    public static void MapFinanceSide(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/admin/rider-pay").WithTags(Tags.Admin).RequireAuthorization(Policies.Finance);

        g.MapGet("/", async (IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<RiderBalanceRow>(new CommandDefinition("""
                SELECT r.user_id, u.full_name, u.phone_e164, r.status,
                       (coalesce(e.earned, 0) - coalesce(p.committed, 0))::bigint AS balance_kobo,
                       coalesce(e.earned, 0)::bigint AS earned_kobo, coalesce(p.paid, 0)::bigint AS paid_kobo, p.last_payout_at
                FROM delivery.rider r
                LEFT JOIN identity.app_user u ON u.id = r.user_id
                LEFT JOIN (SELECT rider_id, sum(amount_kobo) AS earned FROM delivery.rider_earning GROUP BY rider_id) e ON e.rider_id = r.user_id
                LEFT JOIN (
                    SELECT rider_id,
                           sum(amount_kobo) FILTER (WHERE status <> 'failed') AS committed,
                           sum(amount_kobo) FILTER (WHERE status = 'paid') AS paid,
                           max(created_at) FILTER (WHERE status = 'paid') AS last_payout_at
                    FROM delivery.rider_payout GROUP BY rider_id
                ) p ON p.rider_id = r.user_id
                WHERE e.earned IS NOT NULL
                ORDER BY coalesce(e.earned, 0) - coalesce(p.committed, 0) DESC, u.full_name
                """, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        }).WithSummary("Every rider who has earned anything, owed first");

        g.MapPost("/{riderId:guid}/payouts", (Guid riderId, RecordPayout req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IAuditLog audit,
            IRiderPayoutTransfers transfers, CancellationToken ct) =>
            RecordAsync(riderId, req, me, db, outbox, audit, transfers, ct))
            .Validate<RecordPayout>()
            .WithSummary("Send a rider payout through Paystack. Leave the amount out to pay the whole balance. It is marked paid only when Paystack confirms it");
    }

    private static async Task<IResult> RecordAsync(Guid riderId, RecordPayout req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IAuditLog audit,
        IRiderPayoutTransfers transfers, CancellationToken ct)
    {
        Guid id;
        long amount;
        string recipient;
        var created = false;
        await using (var conn = await db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            // Serialise payouts per rider so two clicks cannot pay the same balance twice.
            var rider = await conn.QuerySingleOrDefaultAsync<RiderAccount>(new CommandDefinition(
                "SELECT user_id, transfer_recipient FROM delivery.rider WHERE user_id = @riderId FOR UPDATE", new { riderId }, tx, cancellationToken: ct));
            if (rider is null) return Results.NotFound();

            var existing = await conn.QuerySingleOrDefaultAsync<ExistingPayout>(new CommandDefinition("""
                SELECT id, rider_id, amount_kobo, status, failure, provider_reference, recipient_code
                FROM delivery.rider_payout WHERE reference = @Reference FOR UPDATE
                """, new { req.Reference }, tx, cancellationToken: ct));
            if (existing is not null)
            {
                if (existing.RiderId != riderId)
                    return Error.Conflict("reference_used", "That reference was already used for a different rider.").ToProblem();
                await tx.CommitAsync(ct);
                if (existing.Status is "paid" or "failed")
                    return await ViewAsync(db, riderId, existing.Id, existing.AmountKobo, existing.Status, existing.Failure, existing.ProviderReference, created: false, ct);
                id = existing.Id;
                amount = existing.AmountKobo;
                recipient = existing.RecipientCode ?? "";
            }
            else
            {
                var code = string.IsNullOrWhiteSpace(req.RecipientCode) ? rider.TransferRecipient : req.RecipientCode.Trim();
                if (string.IsNullOrWhiteSpace(code))
                    return Error.Unprocessable("no_payout_account", "Save a Paystack recipient code (RCP_…) for this rider before paying them.").ToProblem();
                // An account in a different name is only paid once operations has accepted it.
                if (await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                        "SELECT EXISTS (SELECT 1 FROM delivery.rider_bank WHERE rider_id = @riderId AND NOT name_matches AND name_accepted_at IS NULL)", new { riderId }, tx, cancellationToken: ct)))
                    return Error.Unprocessable("name_unconfirmed", "The account name differs from the rider's name. Accept it on the rider's card first.").ToProblem();
                if (req.RecipientCode is not null)
                    await conn.ExecuteAsync(new CommandDefinition(
                        "UPDATE delivery.rider SET transfer_recipient = @code WHERE user_id = @riderId", new { code, riderId }, tx, cancellationToken: ct));

                var balance = await conn.ExecuteScalarAsync<long>(new CommandDefinition(RiderEarnings.BalanceSql, new { riderId }, tx, cancellationToken: ct));
                amount = req.AmountKobo ?? balance;
                if (amount <= 0) return Error.Conflict("nothing_owed", "This rider is not owed anything.").ToProblem();
                if (amount > balance) return Error.Unprocessable("exceeds_balance", $"The rider is owed {balance / 100m:N2} naira, which is less than this payout.").ToProblem();

                try
                {
                    id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                        INSERT INTO delivery.rider_payout (rider_id, amount_kobo, reference, note, paid_by, status, recipient_code)
                        VALUES (@riderId, @amount, @Reference, @Note, @me, 'processing', @code) RETURNING id
                        """, new { riderId, amount, req.Reference, req.Note, me = me.Id, code }, tx, cancellationToken: ct));
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    await tx.RollbackAsync(ct);
                    return Error.Conflict("reference_used", "That reference was already used.").ToProblem();
                }
                await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "rider.payout", "rider", riderId.ToString(),
                    Before: new { balanceKobo = balance }, After: new { amountKobo = amount, req.Reference, recipient = code, status = "processing" }), ct);
                await tx.CommitAsync(ct);
                recipient = code;
                created = true;
            }
        }

        if (string.IsNullOrWhiteSpace(recipient))
            return Error.Unprocessable("no_payout_account", "This payout has no Paystack recipient code, so it was not sent.").ToProblem();

        var transfer = await transfers.SendOrVerifyAsync(req.Reference, amount, recipient, ct);
        var status = await PayoutSettlement.ApplyAsync(db, outbox, audit, req.Reference, transfer, ct) ?? transfer.Status;
        var failure = status == transfer.Status ? transfer.Failure : "Paystack reported a different amount, so this payout was not marked paid.";
        return await ViewAsync(db, riderId, id, amount, status, failure, transfer.ProviderReference, created, ct);
    }

    private static async Task<IResult> ViewAsync(IDbConnectionFactory db, Guid riderId, Guid id, long amount, string status, string? failure, string? providerReference, bool created, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var balance = await conn.ExecuteScalarAsync<long>(new CommandDefinition(RiderEarnings.BalanceSql, new { riderId }, cancellationToken: ct));
        var body = new { id, amountKobo = amount, balanceKobo = balance, status, failure, providerReference };
        return created
            ? Results.Created($"/api/v1/admin/rider-pay/{riderId}/payouts/{id}", body)
            : Results.Ok(body);
    }

    private sealed record RiderAccount(Guid UserId, string? TransferRecipient);
    private sealed record ExistingPayout(Guid Id, Guid RiderId, long AmountKobo, string Status, string? Failure, string? ProviderReference, string? RecipientCode);
}

/// <summary>Writes the provider's answer onto the payout row. Paid is recorded only when the amount matches.</summary>
internal static class PayoutSettlement
{
    public static async Task<string?> ApplyAsync(IDbConnectionFactory db, IOutbox outbox, IAuditLog audit, string reference, PayoutTransferResult result, CancellationToken ct)
    {
        if (result.Status is not ("paid" or "pending" or "failed")) return null;
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<OpenPayout>(new CommandDefinition("""
            SELECT id, rider_id, amount_kobo, status, paid_by
            FROM delivery.rider_payout WHERE reference = @reference FOR UPDATE
            """, new { reference }, tx, cancellationToken: ct));
        if (row is null || row.Status is "paid" or "failed")
        {
            await tx.CommitAsync(ct);
            return row?.Status;
        }

        var status = result.Status;
        var failure = result.Failure;
        if (status == "paid" && result.AmountKobo != row.AmountKobo)
        {
            status = "failed";
            failure = "Paystack reported a different amount, so this payout was not marked paid.";
        }
        var updated = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE delivery.rider_payout
            SET status = @status, provider_reference = COALESCE(@provider, provider_reference), failure = left(@failure, 300)
            WHERE id = @id AND status IN ('processing', 'pending')
            """, new { status, provider = result.ProviderReference, failure, id = row.Id }, tx, cancellationToken: ct));
        if (updated == 1 && status == "paid")
            await outbox.EnqueueAsync(conn, tx, new RiderPaidOut(row.Id, row.RiderId, row.AmountKobo, reference), ct);
        if (updated == 1 && status is "paid" or "failed")
            await audit.WriteAsync(conn, tx, new AuditEntry(row.PaidBy, status == "paid" ? "rider.payout.paid" : "rider.payout.failed",
                "rider", row.RiderId.ToString(), After: new { reference, status, failure, result.ProviderReference }), ct);
        await tx.CommitAsync(ct);
        return status;
    }

    private sealed record OpenPayout(Guid Id, Guid RiderId, long AmountKobo, string Status, Guid PaidBy);
}

/// <summary>Backstop for a missed webhook: re-checks payouts Paystack has not confirmed yet.</summary>
internal sealed class RiderPayoutVerifier(IDbConnectionFactory db, IServiceScopeFactory scopes, IOptions<WorkerOptions> workers, ILogger<RiderPayoutVerifier> log)
    : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(10);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var open = (await conn.QueryAsync<(string Reference, long AmountKobo, string Recipient)>(new CommandDefinition("""
            SELECT reference, amount_kobo, recipient_code
            FROM delivery.rider_payout
            WHERE status IN ('processing', 'pending') AND recipient_code IS NOT NULL
            ORDER BY created_at LIMIT 50
            """, cancellationToken: ct))).AsList();
        if (open.Count == 0) return;

        await using var scope = scopes.CreateAsyncScope();
        var transfers = scope.ServiceProvider.GetRequiredService<IRiderPayoutTransfers>();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutbox>();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        foreach (var row in open)
        {
            try
            {
                var result = await transfers.SendOrVerifyAsync(row.Reference, row.AmountKobo, row.Recipient, ct);
                await PayoutSettlement.ApplyAsync(db, outbox, audit, row.Reference, result, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Rider payout {Reference} could not be confirmed", row.Reference);
            }
        }
    }
}

internal sealed class ApplyRiderPayoutResolution(IDbConnectionFactory db, IOutbox outbox, IAuditLog audit) : IIntegrationEventHandler<RiderPayoutResolved>
{
    public Task HandleAsync(RiderPayoutResolved e, CancellationToken ct) =>
        PayoutSettlement.ApplyAsync(db, outbox, audit, e.Reference, new PayoutTransferResult(e.Status, e.AmountKobo, e.ProviderReference, e.Failure), ct);
}
