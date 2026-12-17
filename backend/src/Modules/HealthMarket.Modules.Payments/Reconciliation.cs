using Dapper;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Payments;

public sealed record ReconciliationIssue(long Id, DateOnly Day, string Reference, string Kind, long? OurAmount, long? GatewayAmount, DateTimeOffset CreatedAt);
public sealed record ResolveIssue(string Note);
public sealed record StatementLine(DateTimeOffset At, Guid TxnId, string Direction, long AmountKobo, string Memo);
public sealed record Statement(string Account, DateOnly From, DateOnly To, long CreditsKobo, long DebitsKobo, long NetKobo, IReadOnlyList<StatementLine> Lines);

/// <summary>
/// Compares one Abuja day of successful payments with the provider. A charge the provider has but we
/// never recorded (missed webhook) is fixed automatically when we hold its pending payment row;
/// anything else becomes an issue for finance.
/// </summary>
internal sealed class Reconciler(IDbConnectionFactory db, GatewayRegistry gateways, ChargeProcessor charges,
    IOptions<DeploymentOptions> deployment, ILogger<Reconciler> log)
{
    private readonly TimeZoneInfo _tz = deployment.Value.ResolveTimeZone();

    /// <summary>Checks the day against every provider that is set up here, since money may have moved through either side of a switch.</summary>
    public async Task<(int Checked, int Issues, int AutoFixed)> RunAsync(DateOnly day, CancellationToken ct)
    {
        int checkedTotal = 0, issuesTotal = 0, fixedTotal = 0;
        var names = gateways.Configured.Where(n => n == gateways.ActiveName).Concat(gateways.Configured.Where(n => n != gateways.ActiveName)).ToList();
        foreach (var name in names)
        {
            try
            {
                var (c, i, f) = await RunForAsync(day, gateways.Get(name), ct);
                checkedTotal += c; issuesTotal += i; fixedTotal += f;
            }
            catch (PaymentGatewayException ex) when (name != gateways.ActiveName)
            {
                // The provider that is not switched on may have no history (or no access); that must not hide the active one's result.
                log.LogInformation(ex, "Reconciliation {Day}: could not check {Provider}", day, name);
            }
        }
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO payments.reconciliation_run (day, gateway, checked, issues, auto_fixed) VALUES (@day, @gw, @checked, @issues, @fixedCount)
            ON CONFLICT (day) DO UPDATE SET gateway = EXCLUDED.gateway, checked = EXCLUDED.checked, issues = EXCLUDED.issues, auto_fixed = EXCLUDED.auto_fixed, finished_at = now()
            """, new { day, gw = string.Join('+', names), @checked = checkedTotal, issues = issuesTotal, fixedCount = fixedTotal }, cancellationToken: ct));
        if (issuesTotal > 0) log.LogWarning("Reconciliation {Day}: {Issues} issue(s) need finance review", day, issuesTotal);
        return (checkedTotal, issuesTotal, fixedTotal);
    }

    private async Task<(int Checked, int Issues, int AutoFixed)> RunForAsync(DateOnly day, IPaymentGateway gateway, CancellationToken ct)
    {
        var from = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), _tz.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        var to = from.AddDays(1);
        var theirs = (await gateway.ListSuccessfulAsync(from, to, ct)).ToDictionary(t => t.Reference);

        await using var conn = await db.OpenAsync(ct);
        var ours = (await conn.QueryAsync<(string Reference, long Amount, string Status)>(new CommandDefinition("""
            SELECT reference, amount_kobo, status FROM payments.payment
            WHERE gateway = @gw AND ((paid_at >= @from AND paid_at < @to) OR reference = ANY(@refs))
            """, new { gw = gateway.Name, from, to, refs = theirs.Keys.ToArray() }, cancellationToken: ct))).ToDictionary(p => p.Reference);

        int issues = 0, fixedCount = 0;
        foreach (var t in theirs.Values)
        {
            if (!ours.TryGetValue(t.Reference, out var p) || p.Status != "succeeded" && p.Status is not ("refunded" or "partially_refunded"))
            {
                if (p.Reference is not null && p.Status == "initialized" && await charges.ReconcileAsync(t.Reference, null, ct) == "succeeded")
                {
                    fixedCount++;
                    continue;
                }
                issues += await RecordAsync(conn, day, t.Reference, "missing_locally", p.Reference is null ? null : p.Amount, t.AmountKobo, ct);
            }
            else if (p.Amount != t.AmountKobo)
                issues += await RecordAsync(conn, day, t.Reference, "amount_mismatch", p.Amount, t.AmountKobo, ct);
        }
        foreach (var p in ours.Values.Where(p => p.Status is "succeeded" or "refunded" or "partially_refunded" && !theirs.ContainsKey(p.Reference)))
            issues += await RecordAsync(conn, day, p.Reference, "missing_at_gateway", p.Amount, null, ct);

        return (theirs.Count, issues, fixedCount);
    }

    private static Task<int> RecordAsync(Npgsql.NpgsqlConnection conn, DateOnly day, string reference, string kind, long? ours, long? theirs, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO payments.reconciliation_issue (day, reference, kind, our_amount, gateway_amount) VALUES (@day, @reference, @kind, @ours, @theirs)
            ON CONFLICT (reference, kind) DO NOTHING
            """, new { day, reference, kind, ours, theirs }, cancellationToken: ct));
}

/// <summary>Reconciles yesterday (deployment local date) once per day, after the provider has settled the day.</summary>
internal sealed class DailyReconciliation(IDbConnectionFactory db, IServiceScopeFactory scopes, TimeProvider clock,
    IOptions<WorkerOptions> workers, IOptions<DeploymentOptions> deployment, ILogger<DailyReconciliation> log) : PeriodicWorker(log, workers)
{
    private readonly TimeZoneInfo _tz = deployment.Value.ResolveTimeZone();

    protected override TimeSpan Interval => TimeSpan.FromHours(1);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        var nowLocal = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), _tz);
        if (nowLocal.Hour < 3) return;   // give late webhooks for yesterday time to land
        var day = DateOnly.FromDateTime(nowLocal.DateTime).AddDays(-1);
        await using (var conn = await db.OpenAsync(ct))
            if (await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS (SELECT 1 FROM payments.reconciliation_run WHERE day = @day)", new { day }, cancellationToken: ct)))
                return;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<Reconciler>().RunAsync(day, ct);
    }
}

internal static class FinanceEndpoints
{
    public static void MapFinanceEndpoints(this IEndpointRouteBuilder api)
    {
        var finance = api.MapGroup("/admin/finance").WithTags(Tags.Admin).RequireAuthorization(Policies.Finance);

        finance.MapGet("/reconciliation/issues", async (IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<ReconciliationIssue>(new CommandDefinition("""
                SELECT id, day, reference, kind, our_amount, gateway_amount, created_at FROM payments.reconciliation_issue
                WHERE resolved_at IS NULL ORDER BY day, id LIMIT 500
                """, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        });

        finance.MapPost("/reconciliation/issues/{id:long}/resolve", async (long id, ResolveIssue req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Note)) return Error.Validation("note_required", "Explain how it was resolved.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE payments.reconciliation_issue SET resolved_at = now(), resolved_by = @me, note = @Note WHERE id = @id AND resolved_at IS NULL
                """, new { id, me = me.Id, req.Note }, cancellationToken: ct));
            return n == 0 ? Results.NotFound() : Results.NoContent();
        });

        finance.MapPost("/reconciliation/{day}", async (DateOnly day, Reconciler reconciler, CancellationToken ct) =>
        {
            try { var (checkedCount, issues, autoFixed) = await reconciler.RunAsync(day, ct); return Results.Ok(new { day, @checked = checkedCount, issues, autoFixed }); }
            catch (PaymentGatewayException ex) { return Error.Unavailable("gateway_unavailable", ex.Message).ToProblem(); }
        }).WithSummary("Re-run reconciliation for one Abuja day");

        finance.MapGet("/vendors/{kind}/{vendorId:guid}/statement", (string kind, Guid vendorId, DateOnly from, DateOnly to,
            IDbConnectionFactory db, IOptions<DeploymentOptions> deployment, CancellationToken ct) =>
            StatementAsync(kind, vendorId, from, to, db, deployment.Value.ResolveTimeZone(), ct));

        // Vendors see their own earnings: pharmacy owners, doctors, lab staff.
        api.MapGet("/partner/{kind}/{vendorId:guid}/earnings", async (string kind, Guid vendorId, DateOnly from, DateOnly to, ICurrentUser me,
            IDbConnectionFactory db, IOptions<DeploymentOptions> deployment, CancellationToken ct) =>
        {
            var allowed = kind switch
            {
                "pharmacy" => me.HasPartnerRole(PartnerKinds.Pharmacy, vendorId, Roles.PharmacyOwner),
                "doctor" => me.HasPartnerRole(PartnerKinds.Doctor, vendorId, Roles.Doctor),
                "lab" => me.ActsFor(PartnerKinds.Lab, vendorId),
                _ => false
            };
            return allowed ? await StatementAsync(kind, vendorId, from, to, db, deployment.Value.ResolveTimeZone(), ct) : Results.Forbid();
        }).WithTags(Tags.Partner).RequireAuthorization(Policies.Customer)
          .WithSummary("Ledger statement of what the platform owes you (credits) and refunds deducted (debits) for a date range");
    }

    private static async Task<IResult> StatementAsync(string kind, Guid vendorId, DateOnly from, DateOnly to, IDbConnectionFactory db, TimeZoneInfo tz, CancellationToken ct)
    {
        if (kind is not ("pharmacy" or "doctor" or "lab")) return Results.NotFound();
        if (to < from || to.DayNumber - from.DayNumber > 366) return Error.Validation("range", "Choose a range of at most one year.").ToProblem();
        DateTimeOffset Utc(DateOnly d) => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), tz.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        var account = Ledger.Accounts.VendorPayable(kind, vendorId);

        await using var conn = await db.OpenAsync(ct);
        var lines = (await conn.QueryAsync<StatementLine>(new CommandDefinition("""
            SELECT created_at AS at, txn_id, direction::text AS direction, amount_kobo, coalesce(memo, '') AS memo
            FROM payments.ledger_entry WHERE account = @account AND created_at >= @fromUtc AND created_at < @toUtc
            ORDER BY created_at LIMIT 5000
            """, new { account, fromUtc = Utc(from), toUtc = Utc(to.AddDays(1)) }, cancellationToken: ct))).AsList();
        var credits = lines.Where(l => l.Direction == "C").Sum(l => l.AmountKobo);
        var debits = lines.Where(l => l.Direction == "D").Sum(l => l.AmountKobo);
        return Results.Ok(new Statement(account, from, to, credits, debits, credits - debits, lines));
    }
}
