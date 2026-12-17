namespace HealthMarket.Modules.Payments;

public sealed record LedgerLine(string Account, char Direction, long AmountKobo, string Memo);

/// <summary>
/// Builds balanced double-entry postings. Money is always integer kobo; a posting that does not
/// balance throws before anything reaches the database.
/// </summary>
public static class Ledger
{
    public static class Accounts
    {
        public static string GatewayClearing(string gateway) => $"gateway:{gateway}:clearing";
        public const string ProgramSubsidy = "program:subsidy";
        public static string VendorPayable(string kind, Guid id) => $"vendor:{kind}:{id}:payable";
        public const string Commission = "platform:commission";
        public const string DeliveryFees = "platform:delivery_fees";
        public const string ServiceFees = "platform:service_fees";
        public static string RiderPayable(Guid riderId) => $"rider:{riderId}:payable";
        /// <summary>Rider pay the platform carries itself: failed trips, where the customer was refunded the delivery fee.</summary>
        public const string RiderPayExpense = "platform:rider_pay_expense";
        public const string RiderPayouts = "platform:rider_payouts";
    }

    /// <summary>
    /// Customer paid <paramref name="totalKobo"/> (minus any <paramref name="subsidyKobo"/> covered by a program voucher).
    /// Debit the gateway clearing account and program subsidy; credit the vendor (subtotal less commission),
    /// commission, delivery and service fee revenue.
    /// </summary>
    public static IReadOnlyList<LedgerLine> Payment(string gateway, string vendorKind, Guid vendorId, long totalKobo,
        long subtotalKobo, long commissionKobo, long deliveryKobo, long serviceFeeKobo, long subsidyKobo = 0)
    {
        var cashKobo = totalKobo - subsidyKobo;
        var lines = new List<LedgerLine>
        {
            new(Accounts.GatewayClearing(gateway), 'D', cashKobo, "Customer payment"),
            new(Accounts.ProgramSubsidy, 'D', subsidyKobo, "Program voucher subsidy"),
            new(Accounts.VendorPayable(vendorKind, vendorId), 'C', subtotalKobo - commissionKobo, "Vendor share"),
            new(Accounts.Commission, 'C', commissionKobo, "Commission"),
            new(Accounts.DeliveryFees, 'C', deliveryKobo, "Delivery fee"),
            new(Accounts.ServiceFees, 'C', serviceFeeKobo, "Service fee"),
        };
        return Balanced(lines);
    }

    /// <summary>
    /// A rider earned <paramref name="amountKobo"/>. A delivery is paid out of the delivery fee already collected;
    /// a failed trip is a cost to the platform, because the delivery fee was refunded with the order.
    /// </summary>
    public static IReadOnlyList<LedgerLine> RiderEarning(Guid riderId, string kind, long amountKobo) => Balanced(
    [
        new(kind == "delivery" ? Accounts.DeliveryFees : Accounts.RiderPayExpense, 'D', amountKobo, kind == "delivery" ? "Rider pay: delivery" : "Rider pay: failed trip"),
        new(Accounts.RiderPayable(riderId), 'C', amountKobo, kind == "delivery" ? "Rider pay: delivery" : "Rider pay: failed trip"),
    ]);

    /// <summary>The rider was paid: what the platform owed them goes down, and the money leaves.</summary>
    public static IReadOnlyList<LedgerLine> RiderPayout(Guid riderId, long amountKobo, string reference) => Balanced(
    [
        new(Accounts.RiderPayable(riderId), 'D', amountKobo, $"Rider payout {reference}"),
        new(Accounts.RiderPayouts, 'C', amountKobo, $"Rider payout {reference}"),
    ]);

    /// <summary>Pharmacy order shorthand.</summary>
    public static IReadOnlyList<LedgerLine> OrderPayment(string gateway, Guid pharmacyId, long totalKobo,
        long subtotalKobo, long commissionKobo, long deliveryKobo, long serviceFeeKobo) =>
        Payment(gateway, "pharmacy", pharmacyId, totalKobo, subtotalKobo, commissionKobo, deliveryKobo, serviceFeeKobo);

    /// <summary>
    /// Partial refund (e.g. a consultation cancelled late keeps a fee): reverse the original lines
    /// proportionally, rounding down per line and putting the remainder on the vendor line so the
    /// posting balances to exactly <paramref name="refundKobo"/>.
    /// </summary>
    public static IReadOnlyList<LedgerLine> ReversePartial(IReadOnlyList<LedgerLine> original, long refundKobo)
    {
        var total = original.Where(l => l.Direction == 'D').Sum(l => l.AmountKobo);
        if (refundKobo <= 0 || refundKobo > total) throw new ArgumentOutOfRangeException(nameof(refundKobo));
        if (refundKobo == total) return Reverse(original);

        var credits = original.Where(l => l.Direction == 'C').ToList();
        var scaled = credits.Select(l => l with { AmountKobo = l.AmountKobo * refundKobo / total }).ToList();
        var remainder = refundKobo - scaled.Sum(l => l.AmountKobo);
        var vendor = scaled.FindIndex(l => l.Account.StartsWith("vendor:", StringComparison.Ordinal));
        scaled[vendor < 0 ? 0 : vendor] = scaled[vendor < 0 ? 0 : vendor] with { AmountKobo = scaled[vendor < 0 ? 0 : vendor].AmountKobo + remainder };

        var lines = new List<LedgerLine> { original.First(l => l.Direction == 'D') with { AmountKobo = refundKobo } };
        lines.AddRange(scaled);
        return Reverse(lines);
    }

    /// <summary>Full refund: the exact mirror of the original payment.</summary>
    public static IReadOnlyList<LedgerLine> Reverse(IEnumerable<LedgerLine> original) =>
        Balanced(original.Select(l => l with { Direction = l.Direction == 'D' ? 'C' : 'D', Memo = "Refund: " + l.Memo }).ToList());

    private static List<LedgerLine> Balanced(List<LedgerLine> lines)
    {
        if (lines.Any(l => l.AmountKobo < 0)) throw new InvalidOperationException("Ledger amounts cannot be negative.");
        lines.RemoveAll(l => l.AmountKobo == 0);
        var debits = lines.Where(l => l.Direction == 'D').Sum(l => l.AmountKobo);
        var credits = lines.Where(l => l.Direction == 'C').Sum(l => l.AmountKobo);
        if (debits != credits) throw new InvalidOperationException($"Unbalanced posting: debits {debits} != credits {credits}.");
        return lines;
    }
}

public static class Commission
{
    private sealed record Rule(int RateBps, long FlatKobo);

    /// <summary>Most specific active rule (this pharmacy, else all pharmacies). Commons mode charges zero commission unless opted in.</summary>
    internal static async Task<(long Commission, long PlatformShare)> ForPayableAsync(
        System.Data.IDbConnection conn, HealthMarket.Contracts.PayableInfo p, CancellationToken ct, bool zeroCommission = false)
    {
        if (zeroCommission)
            return (0, p.DeliveryKobo + p.ServiceFeeKobo);
        var rule = await Dapper.SqlMapper.QuerySingleOrDefaultAsync<Rule>(conn, new Dapper.CommandDefinition("""
            SELECT rate_bps, flat_kobo FROM payments.commission_rule
            WHERE vendor_kind = @VendorKind AND (vendor_id = @VendorId OR vendor_id IS NULL)
              AND effective_from <= now() AND (effective_to IS NULL OR effective_to > now())
            ORDER BY vendor_id NULLS LAST, effective_from DESC
            LIMIT 1
            """, new { p.VendorKind, p.VendorId }, cancellationToken: ct))
            ?? throw new InvalidOperationException($"No active commission rule for vendor kind '{p.VendorKind}'. Configure one in payments.commission_rule.");
        var commission = Compute(p.SubtotalKobo, rule.RateBps, rule.FlatKobo);
        return (commission, commission + p.DeliveryKobo + p.ServiceFeeKobo);
    }

    /// <summary>rate (basis points) of subtotal, rounded half-up, plus a flat fee; never more than the subtotal.</summary>
    public static long Compute(long subtotalKobo, int rateBps, long flatKobo) =>
        Math.Min(subtotalKobo, (subtotalKobo * rateBps + 5_000) / 10_000 + flatKobo);
}
