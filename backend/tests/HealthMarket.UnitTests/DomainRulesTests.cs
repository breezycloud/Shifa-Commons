using System.Security.Cryptography;
using System.Text;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Paging;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.Modules.Assistant;
using HealthMarket.Modules.Orders;
using HealthMarket.Modules.Orders.Endpoints;
using HealthMarket.Modules.Payments;
using HealthMarket.Modules.Prescriptions;
using HealthMarket.Modules.Refills;
using Microsoft.Extensions.Options;

namespace HealthMarket.UnitTests;

public class OrderStatusTests
{
    [Theory]
    [InlineData("pending_payment", "placed", true)]
    [InlineData("pending_payment", "expired", true)]
    [InlineData("placed", "accepted", true)]
    [InlineData("ready", "out_for_delivery", true)]
    [InlineData("ready", "accepted", false)]
    [InlineData("pending_payment", "accepted", false)]   // cannot accept an unpaid order
    [InlineData("delivered", "cancelled", false)]
    [InlineData("cancelled", "placed", false)]           // terminal
    [InlineData("out_for_delivery", "delivery_failed", true)]
    [InlineData("delivery_failed", "ready", true)]        // sent again
    [InlineData("delivery_failed", "cancelled", true)]    // full refund
    [InlineData("delivery_failed", "delivered", false)]   // must go out again first
    [InlineData("ready", "delivery_failed", false)]       // only after pickup
    public void Only_legal_transitions_are_allowed(string from, string to, bool allowed) =>
        Assert.Equal(allowed, OrderStatus.CanMove(from, to));

    [Theory]
    [InlineData("cancelled", true)]
    [InlineData("rejected", true)]
    [InlineData("expired", true)]
    [InlineData("delivered", false)]
    public void Unfulfilled_endings_release_stock(string to, bool releases) => Assert.Equal(releases, OrderStatus.ReleasesStock(to));
}

public class MoneyTests
{
    [Theory]
    [InlineData(2_390_000, 150, 50_000, 35_850)]   // 1.5% of ₦23,900
    [InlineData(10_000_000, 150, 50_000, 50_000)]  // capped at ₦500
    [InlineData(33, 150, 50_000, 0)]               // rounds half-up: 0.495 kobo -> 0
    [InlineData(34, 150, 50_000, 1)]               // 0.51 kobo -> 1
    public void Service_fee_rounds_half_up_and_caps(long subtotal, int bps, long cap, long expected) =>
        Assert.Equal(expected, ServiceFee.Compute(subtotal, bps, cap));

    [Theory]
    [InlineData(2_390_000, 1000, 0, 239_000)]
    [InlineData(100, 1000, 500, 100)]              // never more than the subtotal
    [InlineData(1_000_005, 1000, 0, 100_001)]      // 100,000.5 rounds up
    public void Commission_is_rate_plus_flat_capped_at_subtotal(long subtotal, int bps, long flat, long expected) =>
        Assert.Equal(expected, Commission.Compute(subtotal, bps, flat));

    [Fact]
    public void Order_payment_posting_balances_and_skips_zero_lines()
    {
        var pharmacy = Guid.NewGuid();
        var lines = Ledger.OrderPayment("paystack", pharmacy, totalKobo: 2_470_000, subtotalKobo: 2_390_000,
            commissionKobo: 239_000, deliveryKobo: 80_000, serviceFeeKobo: 0);

        Assert.Equal(lines.Where(l => l.Direction == 'D').Sum(l => l.AmountKobo), lines.Where(l => l.Direction == 'C').Sum(l => l.AmountKobo));
        Assert.DoesNotContain(lines, l => l.AmountKobo == 0);
        Assert.Contains(lines, l => l.Account == $"vendor:pharmacy:{pharmacy}:payable" && l.AmountKobo == 2_151_000);
    }

    [Fact]
    public void Unbalanced_posting_is_rejected_before_it_reaches_the_database() =>
        Assert.Throws<InvalidOperationException>(() =>
            Ledger.OrderPayment("paystack", Guid.NewGuid(), totalKobo: 100, subtotalKobo: 90, commissionKobo: 9, deliveryKobo: 0, serviceFeeKobo: 0));

    [Fact]
    public void Refund_reverses_every_line()
    {
        var original = Ledger.OrderPayment("paystack", Guid.NewGuid(), 1_000, 900, 90, 100, 0);
        var reversal = Ledger.Reverse(original);
        Assert.All(original.Zip(reversal), p => Assert.NotEqual(p.First.Direction, p.Second.Direction));
        Assert.Equal(original.Sum(l => l.AmountKobo), reversal.Sum(l => l.AmountKobo));
    }
}

public class PrescriptionRulesTests
{
    private static readonly Guid Patient = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 2);

    [Fact]
    public void Approved_in_date_prescription_with_fills_left_is_valid()
    {
        var check = PrescriptionValidity.Evaluate((Patient, "approved", Today.AddDays(30), (short)2, (short)1), Patient, Today);
        Assert.True(check.IsValid);
        Assert.Equal(2, check.FillsRemaining);   // 1 first fill + 2 refills - 1 used
    }

    [Theory]
    [InlineData("uploaded", 30, 0, 0)]    // not reviewed
    [InlineData("approved", -1, 0, 0)]    // expired yesterday
    [InlineData("approved", 30, 0, 1)]    // single fill already used
    public void Unusable_prescriptions_are_refused(string status, int validForDays, short refills, short used) =>
        Assert.False(PrescriptionValidity.Evaluate((Patient, status, Today.AddDays(validForDays), refills, used), Patient, Today).IsValid);

    [Fact]
    public void Someone_elses_prescription_is_refused() =>
        Assert.False(PrescriptionValidity.Evaluate((Guid.NewGuid(), "approved", Today.AddDays(30), (short)0, (short)0), Patient, Today).IsValid);

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "image/png")]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D }, "application/pdf")]
    [InlineData(new byte[] { 0x4D, 0x5A, 0x90, 0x00 }, null)]   // an .exe renamed to .jpg
    public void Uploads_are_typed_by_content_not_by_header(byte[] header, string? expected) =>
        Assert.Equal(expected, FileSniffer.Detect(header));
}

public class RedFlagTests
{
    [Theory]
    [InlineData("I have chest pain and I'm sweating", "cardiac")]
    [InlineData("my chest dey pain since morning", "cardiac")]
    [InlineData("My father's face is drooping and his speech is slurred", "stroke")]
    [InlineData("I can't breathe properly", "breathing")]
    [InlineData("I want to kill myself", "self_harm")]
    [InlineData("I'm 7 months pregnant and bleeding", "pregnancy")]
    [InlineData("my pikin has fever and convulsion", "child_fever")]
    [InlineData("he took too many pills", "poisoning")]
    public void Emergencies_are_caught_before_any_ai_runs(string text, string category) =>
        Assert.Equal(category, RedFlags.Detect(text)?.Category);

    [Theory]
    [InlineData("Can I take paracetamol with amlodipine?")]
    [InlineData("What are the symptoms of malaria vs typhoid?")]
    [InlineData("How often should I take my vitamin C?")]
    public void Ordinary_questions_are_not_flagged(string text) => Assert.Null(RedFlags.Detect(text));

    [Fact]
    public void Every_emergency_reply_includes_112() => Assert.Contains("112", RedFlags.Detect("chest pain")!.Numbers);
}

public class InfrastructureTests
{
    [Fact]
    public void Cursor_round_trips_and_rejects_garbage()
    {
        var c = new Cursor(DateTimeOffset.FromUnixTimeMilliseconds(1_793_615_682_886), Guid.CreateVersion7());
        Assert.Equal(c, Cursor.Decode(c.Encode()));
        Assert.Null(Cursor.Decode("not-a-cursor"));
        Assert.Null(Cursor.Decode(null));
    }

    [Theory]
    [InlineData("\"2026-11-06T09:00:00+01:00\"", "2026-11-06T08:00:00Z")]   // WAT offset from a phone
    [InlineData("\"2026-11-06T09:00:00\"", "2026-11-06T08:00:00Z")]         // no offset = Abuja local time
    [InlineData("\"2026-11-06T09:00:00Z\"", "2026-11-06T09:00:00Z")]
    public void Incoming_times_are_normalised_to_utc(string json, string expectedUtc)
    {
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new UtcDateTimeOffsetConverter() } };
        var value = System.Text.Json.JsonSerializer.Deserialize<DateTimeOffset>(json, options);
        Assert.Equal(TimeSpan.Zero, value.Offset);
        Assert.Equal(DateTimeOffset.Parse(expectedUtc, System.Globalization.CultureInfo.InvariantCulture), value);
    }

    [Fact]
    public void Wuse_to_Garki_is_about_five_kilometres() =>
        Assert.InRange(Geo.HaversineKm(9.0765, 7.4700, 9.0300, 7.4900), 5.0, 6.0);

    [Fact]
    public void Paystack_webhook_signature_is_hmac_sha512_of_raw_body()
    {
        const string secret = "sk_test_unit";
        var body = Encoding.UTF8.GetBytes("""{"event":"charge.success","data":{"reference":"HM-1"}}""");
        var signature = Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), body));
        var gateway = new PaystackGateway(new HttpClient(), new ProviderCredentials(Options.Create(new PaymentsOptions { PaystackSecretKey = secret }), null!, null!));

        Assert.True(gateway.VerifyWebhookSignature(body, signature));
        Assert.False(gateway.VerifyWebhookSignature(body, signature.Replace(signature[0], signature[0] == 'a' ? 'b' : 'a')));
        Assert.False(gateway.VerifyWebhookSignature("tampered"u8, signature));
        Assert.False(gateway.VerifyWebhookSignature(body, null));
    }
}

public class RefillRulesTests
{
    private static RefillCharger.Due Plan(long? lastSubtotal, int maxIncreaseBps) =>
        new(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "[]", 30, new DateOnly(2026, 11, 2), Guid.NewGuid(), "{}",
            lastSubtotal, maxIncreaseBps, null);

    [Fact]
    public void First_refill_has_no_price_ceiling() => Assert.Null(RefillCharger.MaxSubtotal(Plan(null, 1000)));

    [Theory]
    [InlineData(1_120_000, 1000, 1_232_000)]   // ₦11,200 + 10%
    [InlineData(1_120_000, 0, 1_120_000)]      // patient allows no increase
    [InlineData(333, 1000, 366)]               // rounds down: never charge above the limit
    public void Later_refills_allow_at_most_the_agreed_increase(long last, int bps, long expected) =>
        Assert.Equal(expected, RefillCharger.MaxSubtotal(Plan(last, bps)));
}
