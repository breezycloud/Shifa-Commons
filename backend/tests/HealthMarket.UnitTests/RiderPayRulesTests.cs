using HealthMarket.Modules.Delivery;
using HealthMarket.Modules.Payments;

namespace HealthMarket.UnitTests;

public sealed class RiderPayRulesTests
{
    [Theory]
    [InlineData(80_000, 100, 80_000)]
    [InlineData(80_000, 50, 40_000)]
    [InlineData(80_000, 80, 64_000)]
    [InlineData(333, 50, 166)]        // rounded down to the kobo, never up
    [InlineData(80_000, 0, 0)]
    public void The_rider_share_of_a_fee_rounds_down(long fee, int percent, long expected) =>
        Assert.Equal(expected, DeliveryPayOptions.Share(fee, percent));

    [Fact]
    public void A_delivery_is_paid_from_the_delivery_fees_already_collected()
    {
        var rider = Guid.NewGuid();
        var lines = Ledger.RiderEarning(rider, "delivery", 80_000);
        Assert.Equal(80_000, lines.Single(l => l.Direction == 'D' && l.Account == Ledger.Accounts.DeliveryFees).AmountKobo);
        Assert.Equal(80_000, lines.Single(l => l.Direction == 'C' && l.Account == Ledger.Accounts.RiderPayable(rider)).AmountKobo);
    }

    [Fact]
    public void A_failed_trip_is_a_platform_cost_because_the_fee_was_refunded()
    {
        var rider = Guid.NewGuid();
        var lines = Ledger.RiderEarning(rider, "failed_trip", 40_000);
        Assert.Equal(40_000, lines.Single(l => l.Direction == 'D' && l.Account == Ledger.Accounts.RiderPayExpense).AmountKobo);
        Assert.DoesNotContain(lines, l => l.Account == Ledger.Accounts.DeliveryFees);
    }

    [Fact]
    public void A_payout_settles_what_was_owed()
    {
        var rider = Guid.NewGuid();
        var lines = Ledger.RiderPayout(rider, 25_000, "TRF-1");
        Assert.Equal(('D', Ledger.Accounts.RiderPayable(rider)), (lines[0].Direction, lines[0].Account));
        Assert.Equal(lines.Where(l => l.Direction == 'D').Sum(l => l.AmountKobo), lines.Where(l => l.Direction == 'C').Sum(l => l.AmountKobo));
    }
}
