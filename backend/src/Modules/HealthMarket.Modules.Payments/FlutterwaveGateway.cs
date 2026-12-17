using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.Contracts;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Payments;

/// <summary>
/// Flutterwave (API v3, https://developer.flutterwave.com/docs). Differences from Paystack that this class absorbs:
/// amounts are in naira (not kobo); a payment is keyed by our <c>tx_ref</c> but refunds need Flutterwave's numeric transaction id;
/// the webhook is authenticated by a shared secret header (<c>verif-hash</c>), not an HMAC; payouts go to a bank and account number
/// (so the "recipient code" we keep is a private pointer to an encrypted record in <c>payments.payout_recipient</c>);
/// a vendor's split is a subaccount whose id looks like <c>RS_…</c>; saved cards are charged with a token, and by default that
/// charge asks the customer to authenticate (3DS) unless Flutterwave has enabled NOAUTH for the account.
/// </summary>
internal sealed class FlutterwaveGateway(HttpClient http, ProviderCredentials credentials, IDbConnectionFactory db, IFieldEncryption crypto) : IPaymentGateway
{
    public string Name => "flutterwave";
    public bool SupportsMandates => false;

    // ---------------------------------------------------------------- collecting money

    public async Task<InitializedCharge> InitializeAsync(InitializeCharge r, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["tx_ref"] = r.Reference, ["amount"] = Naira(r.AmountKobo), ["currency"] = "NGN", ["redirect_url"] = r.CallbackUrl,
            ["customer"] = new { email = r.Email },
            // An unpaid checkout should not outlive the hold on the order; five wrong attempts close it.
            ["configurations"] = new { session_duration = 30, max_retry_attempt = 5 }
        };
        AddSplit(body, r.Subaccount, r.PlatformShareKobo);
        using var res = await http.PostAsJsonAsync("payments", body, ct);
        var data = await ReadAsync<HostedLink>(res, ct);
        return new InitializedCharge(data.Link);
    }

    public async Task<VerifiedCharge> VerifyAsync(string reference, CancellationToken ct)
    {
        var d = await FetchByReferenceAsync(reference, ct);
        // Nothing found for this reference means the customer has not paid (the checkout may still be open).
        return d is null ? new VerifiedCharge("abandoned", 0, null, false, null) : ToVerified(d, reference);
    }

    public async Task<VerifiedCharge> ChargeAuthorizationAsync(ChargeAuthorization r, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["token"] = r.AuthorizationCode, ["currency"] = "NGN", ["country"] = "NG", ["amount"] = Naira(r.AmountKobo), ["email"] = r.Email,
            ["tx_ref"] = r.Reference, ["narration"] = "Refill"
        };
        AddSplit(body, r.Subaccount, r.PlatformShareKobo);
        using var res = await http.PostAsJsonAsync("tokenized-charges", body, ct);
        var d = await ReadAsync<TransactionData>(res, ct);
        // "pending" means the bank wants the customer to authenticate; it completes (or not) later, found by verification or the webhook.
        var status = d.Status?.ToLowerInvariant() switch { "successful" => "success", "failed" => "failed", _ => "pending" };
        return new VerifiedCharge(status, ToKobo(d.Amount), r.AuthorizationCode, true, Label(d.Card));
    }

    public async Task<bool> RefundAsync(string reference, long amountKobo, CancellationToken ct)
    {
        // Flutterwave refunds by its own numeric transaction id, so look it up from our reference first.
        var d = await FetchByReferenceAsync(reference, ct) ?? throw new PaymentGatewayException($"Flutterwave has no transaction for {reference}.", 404);
        using var res = await http.PostAsJsonAsync($"transactions/{d.Id}/refund", new { amount = Naira(amountKobo), comments = "Refund" }, ct);
        var refund = await ReadAsync<RefundData>(res, ct);
        // "completed" is Flutterwave's word for "accepted, being paid back"; the money returns to the customer in the days that follow.
        return refund.Status?.StartsWith("completed", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>Flutterwave has no direct-debit mandate for our refill flow; card tokens are used instead.</summary>
    public Task<MandateInitialized> InitializeMandateAsync(string email, string callbackUrl, CancellationToken ct) =>
        throw new PaymentGatewayException("Bank mandates are not available with Flutterwave.", 422);

    public Task<MandateStatus> VerifyMandateAsync(string reference, CancellationToken ct) =>
        throw new PaymentGatewayException("Bank mandates are not available with Flutterwave.", 422);

    /// <summary>Flutterwave has no call to cancel a card token; we stop using it, and it expires on its own after a year.</summary>
    public Task DeactivateAuthorizationAsync(string authorizationCode, CancellationToken ct) => Task.CompletedTask;

    /// <summary>The <c>verif-hash</c> header must equal the secret hash set on the Flutterwave dashboard.</summary>
    public bool VerifyWebhookSignature(ReadOnlySpan<byte> body, string? signature)
    {
        var secret = credentials.WebhookHash("flutterwave");
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(signature)) return false;
        // Compare hashes so the comparison takes the same time whatever the lengths.
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(signature)), SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    }

    public async Task<IReadOnlyList<GatewayTransaction>> ListSuccessfulAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        // Flutterwave filters by calendar date; ask for a day either side and cut to the exact range here.
        var f = from.UtcDateTime.Date.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var t = to.UtcDateTime.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var all = new List<GatewayTransaction>();
        for (var page = 1; page <= 200; page++)
        {
            using var res = await http.GetAsync($"transactions?from={f}&to={t}&status=successful&currency=NGN&page={page}", ct);
            var list = await ReadListAsync<TransactionData>(res, ct);
            foreach (var d in list.Data)
            {
                if (d.TxRef is null || !string.Equals(d.Currency, "NGN", StringComparison.OrdinalIgnoreCase)) continue;
                var paidAt = d.CreatedAt;
                if (paidAt is { } at && (at < from || at >= to)) continue;
                all.Add(new GatewayTransaction(d.TxRef, ToKobo(d.Amount), paidAt));
            }
            if (list.TotalPages is not { } pages || page >= pages) break;
        }
        return all;
    }

    // ---------------------------------------------------------------- paying out

    public async Task<ProviderTransfer?> FindTransferAsync(string reference, CancellationToken ct)
    {
        using var res = await http.GetAsync($"transfers?reference={Uri.EscapeDataString(reference)}", ct);
        var list = await ReadListAsync<TransferData>(res, ct);
        var t = list.Data.FirstOrDefault(x => x.Reference == reference);
        return t is null ? null : ToTransfer(t);
    }

    public async Task<ProviderTransfer> StartTransferAsync(string reference, long amountKobo, string recipientCode, CancellationToken ct)
    {
        var (bankCode, account) = await LoadRecipientAsync(recipientCode, ct);
        using var res = await http.PostAsJsonAsync("transfers", new Dictionary<string, object?>
        {
            ["account_bank"] = bankCode, ["account_number"] = account, ["amount"] = Naira(amountKobo), ["currency"] = "NGN",
            ["narration"] = "Rider payout", ["reference"] = reference
        }, ct);
        return ToTransfer(await ReadAsync<TransferData>(res, ct));
    }

    public async Task<IReadOnlyList<Bank>> ListBanksAsync(CancellationToken ct)
    {
        using var res = await http.GetAsync("banks/NG", ct);
        var list = await ReadAsync<List<BankData>>(res, ct);
        return list.Where(b => !string.IsNullOrWhiteSpace(b.Code) && !string.IsNullOrWhiteSpace(b.Name))
            .Select(b => new Bank(b.Code!, b.Name!)).DistinctBy(b => b.Code).OrderBy(b => b.Name).ToList();
    }

    public async Task<string> ResolveAccountAsync(string bankCode, string accountNumber, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync("accounts/resolve", new { account_number = accountNumber, account_bank = bankCode }, ct);
        try { return (await ReadAsync<ResolveData>(res, ct)).AccountName; }
        catch (PaymentGatewayException ex) when (!ex.Transient) { throw new BankAccountException("That account could not be found. Check the number and the bank."); }
    }

    /// <summary>
    /// Flutterwave pays to a bank and account number, so there is nothing to register with them. We keep the account encrypted
    /// here and hand back an opaque code that fits the same shape as a Paystack recipient code.
    /// </summary>
    public async Task<string> CreateRecipientAsync(string accountName, string bankCode, string accountNumber, CancellationToken ct)
    {
        var code = "RCP_flw" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO payments.payout_recipient (code, gateway, bank_code, account_enc, account_last4, account_name)
            VALUES (@code, 'flutterwave', @bankCode, @enc, @last4, @accountName)
            """, new { code, bankCode, enc = crypto.Encrypt(accountNumber), last4 = accountNumber[^4..], accountName }, cancellationToken: ct));
        return code;
    }

    private async Task<(string BankCode, string Account)> LoadRecipientAsync(string code, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(string BankCode, byte[] Enc)?>(new CommandDefinition(
            "SELECT bank_code, account_enc FROM payments.payout_recipient WHERE code = @code AND gateway = 'flutterwave'", new { code }, cancellationToken: ct));
        if (row is null)
            throw new PaymentGatewayException("This rider's payout account was saved for a different payment provider. Ask the rider to add their bank account again.", 422);
        return (row.Value.BankCode, crypto.Decrypt(row.Value.Enc));
    }

    // ---------------------------------------------------------------- vendor split accounts

    /// <summary>
    /// POST /subaccounts. Flutterwave updates a subaccount by a numeric id we do not keep, so a changed account gets a new subaccount
    /// (the old one is simply never used again). Asking for an account that already has one finds and reuses it.
    /// </summary>
    public async Task<PayoutSubaccount> SaveSubaccountAsync(string? existingCode, string businessName, string bankCode, string accountNumber, decimal percentageCharge,
        string? contactName, string? contactPhone, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["account_bank"] = bankCode, ["account_number"] = accountNumber, ["business_name"] = businessName, ["business_mobile"] = contactPhone ?? "",
            ["country"] = "NG", ["split_type"] = "percentage", ["split_value"] = percentageCharge / 100m
        };
        using var res = await http.PostAsJsonAsync("subaccounts", body, ct);
        try
        {
            var d = await ReadAsync<SubaccountData>(res, ct);
            return new PayoutSubaccount(d.SubaccountId, d.FullName ?? businessName);
        }
        catch (PaymentGatewayException ex) when (ex.Message.Contains("already", StringComparison.OrdinalIgnoreCase))
        {
            using var found = await http.GetAsync($"subaccounts?account_number={Uri.EscapeDataString(accountNumber)}&account_bank={Uri.EscapeDataString(bankCode)}", ct);
            var list = await ReadAsync<List<SubaccountData>>(found, ct);
            var match = list.FirstOrDefault(s => s.AccountNumber == accountNumber && !string.IsNullOrEmpty(s.SubaccountId))
                ?? throw new BankAccountException("The payment provider would not accept this account for payouts. Check the details.");
            return new PayoutSubaccount(match.SubaccountId, match.FullName ?? businessName);
        }
        catch (PaymentGatewayException ex) when (!ex.Transient) { throw new BankAccountException("The payment provider would not accept this account for payouts. Check the details."); }
    }

    /// <summary>Nothing to switch off: once we stop passing the subaccount, nothing is split to it.</summary>
    public Task SetSubaccountActiveAsync(string subaccountCode, bool active, CancellationToken ct) => Task.CompletedTask;

    // ---------------------------------------------------------------- helpers

    public static void Configure(HttpClient http, PaymentsOptions o)
    {
        // The trailing slash matters: relative paths ("payments", "transfers") are added after /v3/.
        http.BaseAddress = new Uri(o.FlutterwaveBaseUrl.TrimEnd('/') + "/");
        http.Timeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>Flutterwave amounts are naira, not kobo.</summary>
    internal static decimal Naira(long kobo) => kobo / 100m;

    internal static long ToKobo(decimal naira) => (long)decimal.Round(naira * 100m, 0, MidpointRounding.AwayFromZero);

    /// <summary>The platform's flat commission goes to the main account; the rest of the payment is the vendor's.</summary>
    private static void AddSplit(Dictionary<string, object?> body, string? subaccount, long platformShareKobo)
    {
        if (subaccount is null) return;
        body["subaccounts"] = new[] { new { id = subaccount, transaction_charge_type = "flat", transaction_charge = Naira(platformShareKobo) } };
    }

    private async Task<TransactionData?> FetchByReferenceAsync(string reference, CancellationToken ct)
    {
        using var res = await http.GetAsync($"transactions/verify_by_reference?tx_ref={Uri.EscapeDataString(reference)}", ct);
        try { return await ReadAsync<TransactionData>(res, ct); }
        catch (PaymentGatewayException ex) when (ex.StatusCode is 400 or 404 && ex.Message.Contains("No transaction", StringComparison.OrdinalIgnoreCase)) { return null; }
    }

    internal static VerifiedCharge ToVerified(TransactionData d, string reference)
    {
        // The money must be naira and must be for the reference we asked about; anything else is not a success for us.
        var ok = string.Equals(d.Currency, "NGN", StringComparison.OrdinalIgnoreCase) && (d.TxRef is null || d.TxRef == reference);
        var status = !ok ? "failed" : d.Status?.ToLowerInvariant() switch { "successful" => "success", "failed" => "failed", _ => "pending" };
        return new VerifiedCharge(status, ToKobo(d.Amount), d.Card?.Token, d.Card?.Token is not null, Label(d.Card));
    }

    internal static ProviderTransfer ToTransfer(TransferData t)
    {
        var status = t.Status?.ToUpperInvariant() switch { "SUCCESSFUL" => "success", "FAILED" => "failed", _ => "pending" };
        return new ProviderTransfer(status, ToKobo(t.Amount), t.Id.ToString(CultureInfo.InvariantCulture));
    }

    private static string? Label(CardData? c) =>
        c is null ? null : $"{(string.IsNullOrWhiteSpace(c.Type) ? "Card" : Capitalise(c.Type))} •• {c.Last4}";

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();

    private static async Task<T> ReadAsync<T>(HttpResponseMessage res, CancellationToken ct)
    {
        Envelope<T>? envelope = null;
        try { envelope = await res.Content.ReadFromJsonAsync<Envelope<T>>(ct); }
        catch (JsonException) { }
        if (!res.IsSuccessStatusCode || envelope is not { Status: "success" } || envelope.Data is null)
            throw new PaymentGatewayException($"Flutterwave {(int)res.StatusCode}: {envelope?.Message ?? res.ReasonPhrase}", res.IsSuccessStatusCode ? 422 : (int)res.StatusCode);
        return envelope.Data;
    }

    private static async Task<(List<T> Data, int? TotalPages)> ReadListAsync<T>(HttpResponseMessage res, CancellationToken ct)
    {
        ListEnvelope<T>? envelope = null;
        try { envelope = await res.Content.ReadFromJsonAsync<ListEnvelope<T>>(ct); }
        catch (JsonException) { }
        if (!res.IsSuccessStatusCode || envelope is not { Status: "success" })
            throw new PaymentGatewayException($"Flutterwave {(int)res.StatusCode}: {envelope?.Message ?? res.ReasonPhrase}", res.IsSuccessStatusCode ? 422 : (int)res.StatusCode);
        return (envelope.Data ?? [], envelope.Meta?.PageInfo?.TotalPages);
    }

    private sealed record Envelope<T>(string? Status, string? Message, T? Data);
    private sealed record ListEnvelope<T>(string? Status, string? Message, List<T>? Data, ListMeta? Meta);
    private sealed record ListMeta([property: JsonPropertyName("page_info")] PageInfo? PageInfo);
    private sealed record PageInfo([property: JsonPropertyName("total_pages")] int? TotalPages);
    private sealed record HostedLink(string Link);
    private sealed record BankData(string? Code, string? Name);
    private sealed record ResolveData([property: JsonPropertyName("account_name")] string AccountName);
    private sealed record RefundData(string? Status);

    internal sealed record CardData(
        [property: JsonPropertyName("last_4digits")] string? Last4, string? Type, string? Token);

    internal sealed record TransactionData(
        long Id, [property: JsonPropertyName("tx_ref")] string? TxRef, decimal Amount, string? Currency, string? Status,
        [property: JsonPropertyName("created_at")] DateTimeOffset? CreatedAt, CardData? Card);

    internal sealed record TransferData(long Id, string? Reference, decimal Amount, string? Status);

    internal sealed record SubaccountData(
        [property: JsonPropertyName("subaccount_id")] string SubaccountId,
        [property: JsonPropertyName("full_name")] string? FullName,
        [property: JsonPropertyName("account_number")] string? AccountNumber);
}
