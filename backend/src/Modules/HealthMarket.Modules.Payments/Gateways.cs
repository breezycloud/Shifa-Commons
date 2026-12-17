using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Payments;

public sealed record InitializeCharge(string Reference, string Email, long AmountKobo, string? Subaccount, long PlatformShareKobo, string CallbackUrl);
public sealed record InitializedCharge(string AuthorizationUrl);

/// <param name="Status">Provider status: success, failed, abandoned, reversed, pending, ongoing, ...</param>
public sealed record VerifiedCharge(string Status, long AmountKobo, string? AuthorizationCode, bool Reusable, string? CardLabel)
{
    public bool Succeeded => Status == "success";
    /// <summary>
    /// Definitely not going to succeed. Anything else may still complete: pending, ongoing, queued, and "abandoned", which is what
    /// the provider reports for a checkout the customer has opened but not paid yet. They can still pay it.
    /// </summary>
    public bool Failed => Status is "failed" or "reversed";
}

public sealed record ChargeAuthorization(string Reference, string Email, long AmountKobo, string AuthorizationCode,
                                         string? Subaccount, long PlatformShareKobo);

public sealed record MandateInitialized(string Reference, string RedirectUrl);
public sealed record GatewayTransaction(string Reference, long AmountKobo, DateTimeOffset? PaidAt);

/// <param name="Status">Provider transfer status: success, pending, otp, failed, reversed, abandoned, blocked, ...</param>
public sealed record ProviderTransfer(string Status, long AmountKobo, string? ProviderReference);
public sealed record MandateStatus(bool Active, string? AuthorizationCode, string? Bank);

/// <summary>
/// Payment provider port. Paystack in production. Field names follow Paystack's published
/// OpenAPI specification (github.com/PaystackOSS/openapi, dist/paystack.yaml).
/// </summary>
public interface IPaymentGateway
{
    string Name { get; }
    /// <summary>Whether bank direct-debit mandates (refills from a bank account) can be set up with this provider.</summary>
    bool SupportsMandates { get; }
    Task<InitializedCharge> InitializeAsync(InitializeCharge request, CancellationToken ct);
    /// <summary>Always re-query the provider; never trust webhook bodies for amounts or status.</summary>
    Task<VerifiedCharge> VerifyAsync(string reference, CancellationToken ct);
    /// <returns>true when the provider already confirms the refund as accepted, so no later confirmation is needed; false when a webhook will say.</returns>
    Task<bool> RefundAsync(string reference, long amountKobo, CancellationToken ct);
    /// <summary>Charges a saved authorization. The email must be the one the authorization was created with.</summary>
    Task<VerifiedCharge> ChargeAuthorizationAsync(ChargeAuthorization request, CancellationToken ct);
    /// <summary>Starts a bank direct-debit mandate; the customer approves it at the returned URL.</summary>
    Task<MandateInitialized> InitializeMandateAsync(string email, string callbackUrl, CancellationToken ct);
    Task<MandateStatus> VerifyMandateAsync(string reference, CancellationToken ct);
    /// <summary>Stops future charges on a saved card or mandate at the provider.</summary>
    Task DeactivateAuthorizationAsync(string authorizationCode, CancellationToken ct);
    bool VerifyWebhookSignature(ReadOnlySpan<byte> body, string? signature);
    /// <summary>All successful transactions in [from, to) (UTC), across pages.</summary>
    Task<IReadOnlyList<GatewayTransaction>> ListSuccessfulAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
    /// <summary>The transfer created with this reference, or null when the provider has none.</summary>
    Task<ProviderTransfer?> FindTransferAsync(string reference, CancellationToken ct);
    /// <summary>Creates a transfer from the platform balance. The reference is the idempotency key.</summary>
    Task<ProviderTransfer> StartTransferAsync(string reference, long amountKobo, string recipientCode, CancellationToken ct);
    /// <summary>Nigerian banks the provider can pay out to.</summary>
    Task<IReadOnlyList<Bank>> ListBanksAsync(CancellationToken ct);
    /// <summary>Who the bank says owns this account. Throws <see cref="BankAccountException"/> when the number or bank is wrong.</summary>
    Task<string> ResolveAccountAsync(string bankCode, string accountNumber, CancellationToken ct);
    /// <summary>Registers an account as a payout recipient and returns its code.</summary>
    Task<string> CreateRecipientAsync(string accountName, string bankCode, string accountNumber, CancellationToken ct);
    /// <summary>POST /subaccount, or PUT /subaccount/{code} when <paramref name="existingCode"/> is given. Returns the subaccount code and the account name the provider holds.</summary>
    Task<PayoutSubaccount> SaveSubaccountAsync(string? existingCode, string businessName, string bankCode, string accountNumber, decimal percentageCharge,
        string? contactName, string? contactPhone, CancellationToken ct);
    Task SetSubaccountActiveAsync(string subaccountCode, bool active, CancellationToken ct);
}

public sealed class PaymentsOptions
{
    public const string Section = "Payments";
    /// <summary>"program" (zero-fee NGO / subsidy), "paystack", "flutterwave", or "fake" (local dev/tests only).</summary>
    public string Gateway { get; set; } = "program";
    public bool? VouchersEnabled { get; set; }
    public string PaystackSecretKey { get; set; } = "";
    public string PaystackBaseUrl { get; set; } = "https://api.paystack.co";
    /// <summary>Flutterwave secret key (FLWSECK_… live, FLWSECK_TEST-… test). Needed only when Gateway is "flutterwave".</summary>
    public string FlutterwaveSecretKey { get; set; } = "";
    public string FlutterwaveBaseUrl { get; set; } = "https://api.flutterwave.com/v3";
    /// <summary>The "secret hash" set under Settings → Webhooks on the Flutterwave dashboard. Flutterwave sends it back in the <c>verif-hash</c> header.</summary>
    public string FlutterwaveWebhookHash { get; set; } = "";
    /// <summary>Where Paystack sends the customer after checkout (the app's deep link / web page).</summary>
    public string CallbackUrl { get; set; } = "";
    /// <summary>Where Paystack sends the customer after approving a bank mandate.</summary>
    public string MandateCallbackUrl { get; set; } = "";
    /// <summary>
    /// Optional. Where the "Back to the app" button on the return pages goes: an app link (e.g. kora://payment-return) or the web
    /// app's address. Without it the pages tell the customer to go back to the app themselves.
    /// </summary>
    public string ReturnAppUrl { get; set; } = "";
    /// <summary>Card gateways require an email; phone-only customers get {userId}@{domain}. Must be a domain the deploying organization controls.</summary>
    public string PlaceholderEmailDomain { get; set; } = "";

    /// <summary>Stable per customer: Paystack only charges a saved authorization with the email it was created under.</summary>
    public string CustomerEmail(Guid userId) => $"{userId:N}@{(string.IsNullOrWhiteSpace(PlaceholderEmailDomain) ? "customers.example.com" : PlaceholderEmailDomain)}";
}

internal sealed class PaystackGateway(HttpClient http, ProviderCredentials credentials) : IPaymentGateway
{
    public string Name => "paystack";
    public bool SupportsMandates => true;

    public async Task<InitializedCharge> InitializeAsync(InitializeCharge r, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["email"] = r.Email, ["amount"] = r.AmountKobo, ["reference"] = r.Reference, ["currency"] = "NGN",
            ["callback_url"] = r.CallbackUrl,
            ["channels"] = new[] { "card", "bank", "bank_transfer", "ussd" }
        };
        AddSplit(body, r.Subaccount, r.PlatformShareKobo);
        using var res = await http.PostAsJsonAsync("/transaction/initialize", body, ct);
        var payload = await ReadAsync<InitData>(res, ct);
        return new InitializedCharge(payload.AuthorizationUrl);
    }

    public async Task<VerifiedCharge> VerifyAsync(string reference, CancellationToken ct)
    {
        using var res = await http.GetAsync($"/transaction/verify/{Uri.EscapeDataString(reference)}", ct);
        var d = await ReadAsync<VerifyData>(res, ct);
        return new VerifiedCharge(d.Status, d.Amount, d.Authorization?.AuthorizationCode, d.Authorization?.Reusable ?? false, Label(d.Authorization));
    }

    public async Task<VerifiedCharge> ChargeAuthorizationAsync(ChargeAuthorization r, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["authorization_code"] = r.AuthorizationCode, ["email"] = r.Email, ["amount"] = r.AmountKobo,
            ["reference"] = r.Reference, ["currency"] = "NGN",
            ["queue"] = true   // scheduled charges: Paystack queues them to avoid overload errors
        };
        AddSplit(body, r.Subaccount, r.PlatformShareKobo);
        using var res = await http.PostAsJsonAsync("/transaction/charge_authorization", body, ct);
        var d = await ReadAsync<VerifyData>(res, ct);
        return new VerifiedCharge(d.Status, d.Amount, r.AuthorizationCode, true, null);
    }

    public async Task<bool> RefundAsync(string reference, long amountKobo, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync("/refund", new { transaction = reference, amount = amountKobo }, ct);
        await ReadAsync<object>(res, ct);
        return false;   // Paystack confirms with a refund.processed webhook
    }

    public async Task<MandateInitialized> InitializeMandateAsync(string email, string callbackUrl, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync("/customer/authorization/initialize",
            new { email, channel = "direct_debit", callback_url = callbackUrl }, ct);
        var d = await ReadAsync<MandateInitData>(res, ct);
        return new MandateInitialized(d.Reference, d.RedirectUrl);
    }

    public async Task<MandateStatus> VerifyMandateAsync(string reference, CancellationToken ct)
    {
        using var res = await http.GetAsync($"/customer/authorization/verify/{Uri.EscapeDataString(reference)}", ct);
        var d = await ReadAsync<MandateVerifyData>(res, ct);
        return new MandateStatus(d.Active, d.AuthorizationCode, d.Bank);
    }

    public async Task DeactivateAuthorizationAsync(string authorizationCode, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync("/customer/authorization/deactivate", new { authorization_code = authorizationCode }, ct);
        await ReadAsync<object>(res, ct);
    }

    public bool VerifyWebhookSignature(ReadOnlySpan<byte> body, string? signature)
    {
        var secret = credentials.SecretKey("paystack");
        if (string.IsNullOrEmpty(signature) || string.IsNullOrEmpty(secret)) return false;
        var expected = Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), body));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature));
    }

    public async Task<IReadOnlyList<GatewayTransaction>> ListSuccessfulAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var all = new List<GatewayTransaction>();
        for (var page = 1; ; page++)
        {
            var url = $"/transaction?status=success&per_page=100&page={page}" +
                      $"&from={Uri.EscapeDataString(from.UtcDateTime.ToString("O"))}&to={Uri.EscapeDataString(to.UtcDateTime.ToString("O"))}";
            using var res = await http.GetAsync(url, ct);
            ListEnvelope? env = null;
            try { env = await res.Content.ReadFromJsonAsync<ListEnvelope>(ct); }
            catch (System.Text.Json.JsonException) { }
            if (!res.IsSuccessStatusCode || env is not { Status: true })
                throw new PaymentGatewayException($"Paystack {(int)res.StatusCode}: {env?.Message ?? res.ReasonPhrase}", (int)res.StatusCode);
            all.AddRange(env.Data.Select(t => new GatewayTransaction(t.Reference, t.Amount, t.PaidAt)));
            if (env.Meta is null || page >= env.Meta.PageCount || env.Data.Count == 0) break;
        }
        return all;
    }

    public async Task<ProviderTransfer?> FindTransferAsync(string reference, CancellationToken ct)
    {
        using var res = await http.GetAsync($"/transfer/verify/{Uri.EscapeDataString(reference)}", ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        Envelope<TransferData>? envelope = null;
        try { envelope = await res.Content.ReadFromJsonAsync<Envelope<TransferData>>(ct); }
        catch (System.Text.Json.JsonException) { }
        if (res.IsSuccessStatusCode && envelope is { Status: true, Data: not null })
            return new ProviderTransfer(envelope.Data.Status, envelope.Data.Amount, envelope.Data.TransferCode);
        var message = envelope?.Message ?? res.ReasonPhrase ?? "";
        if (message.Contains("not found", StringComparison.OrdinalIgnoreCase)) return null;
        throw new PaymentGatewayException($"Paystack {(int)res.StatusCode}: {message}", (int)res.StatusCode);
    }

    public async Task<ProviderTransfer> StartTransferAsync(string reference, long amountKobo, string recipientCode, CancellationToken ct)
    {
        // POST is not retried: the HTTP client disables retries for unsafe methods, and the reference is unique.
        using var res = await http.PostAsJsonAsync("/transfer", new Dictionary<string, object?>
        {
            ["source"] = "balance",
            ["amount"] = amountKobo,
            ["recipient"] = recipientCode,
            ["reference"] = reference,
            ["reason"] = "Rider payout",
            ["currency"] = "NGN"
        }, ct);
        var d = await ReadAsync<TransferData>(res, ct);
        return new ProviderTransfer(d.Status, d.Amount, d.TransferCode);
    }

    public async Task<IReadOnlyList<Bank>> ListBanksAsync(CancellationToken ct)
    {
        var banks = new List<Bank>();
        string? cursor = null;
        for (var page = 0; page < 10; page++)
        {
            var url = "/bank?country=nigeria&currency=NGN&perPage=100&use_cursor=true" + (cursor is null ? "" : "&next=" + Uri.EscapeDataString(cursor));
            using var res = await http.GetAsync(url, ct);
            BankListEnvelope? list = null;
            try { list = await res.Content.ReadFromJsonAsync<BankListEnvelope>(ct); }
            catch (System.Text.Json.JsonException) { }
            if (!res.IsSuccessStatusCode || list is not { Status: true, Data: not null })
                throw new PaymentGatewayException($"Paystack {(int)res.StatusCode}: {list?.Message ?? res.ReasonPhrase}", (int)res.StatusCode);
            banks.AddRange(list.Data.Where(b => b.Active != false && !string.IsNullOrWhiteSpace(b.Code) && !string.IsNullOrWhiteSpace(b.Name)).Select(b => new Bank(b.Code!, b.Name!)));
            cursor = list.Meta?.Next;
            if (string.IsNullOrEmpty(cursor)) break;
        }
        return banks.DistinctBy(b => b.Code).OrderBy(b => b.Name).ToList();
    }

    public async Task<string> ResolveAccountAsync(string bankCode, string accountNumber, CancellationToken ct)
    {
        using var res = await http.GetAsync($"/bank/resolve?account_number={Uri.EscapeDataString(accountNumber)}&bank_code={Uri.EscapeDataString(bankCode)}", ct);
        try { return (await ReadAsync<ResolveData>(res, ct)).AccountName; }
        catch (PaymentGatewayException ex) when (!ex.Transient) { throw new BankAccountException("That account could not be found. Check the number and the bank."); }
    }

    public async Task<string> CreateRecipientAsync(string accountName, string bankCode, string accountNumber, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync("/transferrecipient", new Dictionary<string, object?>
        {
            ["type"] = "nuban", ["name"] = accountName, ["account_number"] = accountNumber, ["bank_code"] = bankCode, ["currency"] = "NGN"
        }, ct);
        try { return (await ReadAsync<RecipientData>(res, ct)).RecipientCode; }
        catch (PaymentGatewayException ex) when (!ex.Transient) { throw new BankAccountException("The bank would not accept this account for payouts. Check the details."); }
    }

    public async Task<PayoutSubaccount> SaveSubaccountAsync(string? existingCode, string businessName, string bankCode, string accountNumber, decimal percentageCharge,
        string? contactName, string? contactPhone, CancellationToken ct)
    {
        // Paystack's reference lists the bank field as bank_code and its example uses settlement_bank; both are sent so either reading works.
        var body = new Dictionary<string, object?>
        {
            ["business_name"] = businessName, ["settlement_bank"] = bankCode, ["bank_code"] = bankCode, ["account_number"] = accountNumber,
            ["percentage_charge"] = percentageCharge, ["primary_contact_name"] = contactName, ["primary_contact_phone"] = contactPhone
        };
        if (existingCode is not null) body["active"] = true;
        using var res = existingCode is null
            ? await http.PostAsJsonAsync("/subaccount", body, ct)
            : await http.PutAsJsonAsync("/subaccount/" + Uri.EscapeDataString(existingCode), body, ct);
        try
        {
            var d = await ReadAsync<SubaccountData>(res, ct);
            return new PayoutSubaccount(d.SubaccountCode, d.AccountName ?? businessName);
        }
        catch (PaymentGatewayException ex) when (ex.Message.Contains("cannot add subaccount", StringComparison.OrdinalIgnoreCase))
        {
            // Paystack's answer when the integration is not enabled for subaccounts (seen on a starter business in test mode): the details are fine.
            throw new PayoutSetupUnavailableException("Payout accounts cannot be set up right now. Your sales are kept safe by Shifa and paid to you until this works. Please try again later.");
        }
        catch (PaymentGatewayException ex) when (!ex.Transient) { throw new BankAccountException("The payment provider would not accept this account for payouts. Check the details."); }
    }

    public async Task SetSubaccountActiveAsync(string subaccountCode, bool active, CancellationToken ct)
    {
        using var res = await http.PutAsJsonAsync("/subaccount/" + Uri.EscapeDataString(subaccountCode), new Dictionary<string, object?> { ["active"] = active }, ct);
        await ReadAsync<SubaccountData>(res, ct);
    }

    public static void Configure(HttpClient http, PaymentsOptions o)
    {
        http.BaseAddress = new Uri(o.PaystackBaseUrl);
        http.Timeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// With a subaccount, transaction_charge is the platform's flat share (Paystack types it as a string)
    /// and the rest settles to the vendor; bearer=account means the platform pays Paystack's fee.
    /// </summary>
    private static void AddSplit(Dictionary<string, object?> body, string? subaccount, long platformShareKobo)
    {
        if (subaccount is null) return;
        body["subaccount"] = subaccount;
        body["transaction_charge"] = platformShareKobo.ToString(CultureInfo.InvariantCulture);
        body["bearer"] = "account";
    }

    private static string? Label(AuthorizationData? a) => a switch
    {
        null => null,
        { Channel: "direct_debit" } => $"{a.Bank ?? "Bank"} mandate",
        _ => $"{a.Brand ?? a.CardType ?? "Card"} •• {a.Last4}"
    };

    private static async Task<T> ReadAsync<T>(HttpResponseMessage res, CancellationToken ct)
    {
        Envelope<T>? envelope = null;
        try { envelope = await res.Content.ReadFromJsonAsync<Envelope<T>>(ct); }
        catch (System.Text.Json.JsonException) { }
        if (!res.IsSuccessStatusCode || envelope is not { Status: true })
            throw new PaymentGatewayException($"Paystack {(int)res.StatusCode}: {envelope?.Message ?? res.ReasonPhrase}", (int)res.StatusCode);
        return envelope.Data!;
    }

    private sealed record Envelope<T>(bool Status, string? Message, T? Data);
    private sealed record BankListEnvelope(bool Status, string? Message, List<BankData>? Data, BankMeta? Meta);
    private sealed record BankData(string? Name, string? Code, bool? Active);
    private sealed record BankMeta(string? Next);
    private sealed record ResolveData([property: JsonPropertyName("account_name")] string AccountName);
    private sealed record SubaccountData([property: JsonPropertyName("subaccount_code")] string SubaccountCode, [property: JsonPropertyName("account_name")] string? AccountName);
    private sealed record RecipientData([property: JsonPropertyName("recipient_code")] string RecipientCode);
    private sealed record InitData([property: JsonPropertyName("authorization_url")] string AuthorizationUrl);
    private sealed record VerifyData(string Status, long Amount, AuthorizationData? Authorization);
    private sealed record AuthorizationData(
        [property: JsonPropertyName("authorization_code")] string AuthorizationCode,
        string? Brand, string? Last4, bool Reusable, string? Channel, string? Bank,
        [property: JsonPropertyName("card_type")] string? CardType);
    private sealed record ListEnvelope(bool Status, string? Message, List<ListItem> Data, ListMeta? Meta);
    private sealed record ListItem(string Reference, long Amount, [property: JsonPropertyName("paid_at")] DateTimeOffset? PaidAt);
    private sealed record ListMeta(int PageCount);
    private sealed record MandateInitData([property: JsonPropertyName("redirect_url")] string RedirectUrl, string Reference);
    private sealed record MandateVerifyData(
        [property: JsonPropertyName("authorization_code")] string? AuthorizationCode, bool Active, string? Bank);
    private sealed record TransferData(string Status, long Amount, [property: JsonPropertyName("transfer_code")] string? TransferCode);
}

public sealed class PaymentGatewayException(string message, int statusCode = 0) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    /// <summary>A later attempt may still succeed. 0 means the status was not recorded, so it is treated as retryable.</summary>
    public bool Transient => StatusCode is 0 or 408 or 429 or >= 500;
}

/// <summary>
/// In-process gateway for local development and automated tests only (the host refuses it in
/// Production). Charges succeed when "completed" through the dev endpoint.
/// </summary>
internal sealed class FakeGateway : IPaymentGateway
{
    public bool SupportsMandates => true;
    private readonly ConcurrentDictionary<string, (long Amount, string Status)> _charges = new();
    private readonly ConcurrentDictionary<string, bool> _mandates = new();

    public string Name => "fake";

    /// <summary>Tests: the next saved-card charge is declined (insufficient funds).</summary>
    public bool DeclineNextCharge { get; set; }

    /// <summary>Tests: the next transfer is rejected before it is stored (a definite provider rejection).</summary>
    public bool FailNextTransfer { get; set; }

    /// <summary>Tests: status stored for the next transfer. Reset to success after it is used.</summary>
    public string NextTransferStatus { get; set; } = "success";

    /// <summary>Tests: amount the next transfer reports, when it must disagree with the payout.</summary>
    public long? NextTransferAmount { get; set; }

    /// <summary>How many transfers this gateway has actually created.</summary>
    public int TransfersStarted { get; private set; }

    private readonly ConcurrentDictionary<string, ProviderTransfer> _transfers = new();

    public Task<InitializedCharge> InitializeAsync(InitializeCharge r, CancellationToken ct)
    {
        // Like the real provider: a started checkout reports "abandoned" until the customer completes it.
        _charges[r.Reference] = (r.AmountKobo, "abandoned");
        return Task.FromResult(new InitializedCharge($"/api/v1/dev/payments/{r.Reference}/succeed"));
    }

    /// <summary>The customer completed checkout (dev endpoint).</summary>
    public void Complete(string reference)
    {
        if (_charges.TryGetValue(reference, out var c)) _charges[reference] = (c.Amount, "success");
    }

    public Task<VerifiedCharge> VerifyAsync(string reference, CancellationToken ct) =>
        Task.FromResult(_charges.TryGetValue(reference, out var c)
            ? new VerifiedCharge(c.Status, c.Amount, "AUTH_fake", true, "Test card •• 4081")
            : new VerifiedCharge("abandoned", 0, null, false, null));

    public Task<VerifiedCharge> ChargeAuthorizationAsync(ChargeAuthorization r, CancellationToken ct)
    {
        var status = DeclineNextCharge ? "failed" : "success";
        DeclineNextCharge = false;
        _charges[r.Reference] = (r.AmountKobo, status);
        return Task.FromResult(new VerifiedCharge(status, r.AmountKobo, r.AuthorizationCode, true, null));
    }

    /// <summary>Tests: the provider confirms refunds in the same answer, as Flutterwave can, instead of by a later webhook.</summary>
    public bool RefundsConfirmAtOnce { get; set; }

    public Task<bool> RefundAsync(string reference, long amountKobo, CancellationToken ct) => Task.FromResult(RefundsConfirmAtOnce);

    public Task<MandateInitialized> InitializeMandateAsync(string email, string callbackUrl, CancellationToken ct)
    {
        var reference = $"MND{Guid.NewGuid():N}";
        _mandates[reference] = false;
        return Task.FromResult(new MandateInitialized(reference, $"/api/v1/dev/mandates/{reference}/activate"));
    }

    public void ActivateMandate(string reference) => _mandates[reference] = true;

    public Task<MandateStatus> VerifyMandateAsync(string reference, CancellationToken ct) =>
        Task.FromResult(_mandates.TryGetValue(reference, out var active) && active
            ? new MandateStatus(true, $"AUTH_{reference}", "Test Bank")
            : new MandateStatus(false, null, null));

    public Task DeactivateAuthorizationAsync(string authorizationCode, CancellationToken ct) => Task.CompletedTask;

    public bool VerifyWebhookSignature(ReadOnlySpan<byte> body, string? signature) => false;

    /// <summary>The fake gateway keeps no dates; it reports every successful charge it has seen.</summary>
    public Task<IReadOnlyList<GatewayTransaction>> ListSuccessfulAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<GatewayTransaction>>(_charges.Where(c => c.Value.Status == "success")
            .Select(c => new GatewayTransaction(c.Key, c.Value.Amount, null)).ToList());

    public Task<ProviderTransfer?> FindTransferAsync(string reference, CancellationToken ct) =>
        Task.FromResult(_transfers.TryGetValue(reference, out var transfer) ? transfer : null);

    public Task<ProviderTransfer> StartTransferAsync(string reference, long amountKobo, string recipientCode, CancellationToken ct)
    {
        if (_transfers.TryGetValue(reference, out var existing)) return Task.FromResult(existing);
        if (FailNextTransfer)
        {
            FailNextTransfer = false;
            throw new PaymentGatewayException("Paystack 400: insufficient balance", 400);
        }
        var amount = NextTransferAmount ?? amountKobo;
        NextTransferAmount = null;
        var status = NextTransferStatus;
        NextTransferStatus = "success";
        TransfersStarted++;
        var created = new ProviderTransfer(status, amount, "TRF_" + reference);
        _transfers[reference] = created;
        return Task.FromResult(created);
    }

    private static readonly Bank[] FakeBanks = [new("011", "First Bank of Nigeria"), new("033", "United Bank for Africa"), new("044", "Access Bank"),
                                                new("057", "Zenith Bank"), new("058", "Guaranty Trust Bank")];

    /// <summary>Tests: the name the next account check returns (default "TEST ACCOUNT ####" with the last four digits).</summary>
    public string? NextAccountName { get; set; }

    public Task<IReadOnlyList<Bank>> ListBanksAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Bank>>(FakeBanks);

    public Task<string> ResolveAccountAsync(string bankCode, string accountNumber, CancellationToken ct)
    {
        if (FakeBanks.All(b => b.Code != bankCode) || accountNumber.All(c => c == '0')) throw new BankAccountException("That account could not be found. Check the number and the bank.");
        var name = NextAccountName ?? $"TEST ACCOUNT {accountNumber[^4..]}";
        NextAccountName = null;
        return Task.FromResult(name);
    }

    public Task<string> CreateRecipientAsync(string accountName, string bankCode, string accountNumber, CancellationToken ct) =>
        Task.FromResult($"RCP_fake{bankCode}{accountNumber[^4..]}");

    /// <summary>Tests: every subaccount call in order, as "create|update|deactivate code bank last4 percentage".</summary>
    public ConcurrentQueue<string> SubaccountCalls { get; } = new();

    public Task<PayoutSubaccount> SaveSubaccountAsync(string? existingCode, string businessName, string bankCode, string accountNumber, decimal percentageCharge,
        string? contactName, string? contactPhone, CancellationToken ct)
    {
        if (FakeBanks.All(b => b.Code != bankCode) || accountNumber.All(c => c == '0')) throw new BankAccountException("That account could not be found. Check the number and the bank.");
        var code = existingCode ?? $"ACCT_fake{bankCode}{accountNumber[^4..]}{Interlocked.Increment(ref _subaccounts)}";
        SubaccountCalls.Enqueue($"{(existingCode is null ? "create" : "update")} {code} {bankCode} {accountNumber[^4..]} {percentageCharge.ToString(CultureInfo.InvariantCulture)}");
        return Task.FromResult(new PayoutSubaccount(code, NextAccountName ?? $"TEST ACCOUNT {accountNumber[^4..]}"));
    }

    private int _subaccounts;

    public Task SetSubaccountActiveAsync(string subaccountCode, bool active, CancellationToken ct)
    {
        SubaccountCalls.Enqueue($"{(active ? "activate" : "deactivate")} {subaccountCode}");
        return Task.CompletedTask;
    }

    /// <summary>Tests: the provider later reports this transfer as successful.</summary>
    public void CompleteTransfer(string reference)
    {
        if (_transfers.TryGetValue(reference, out var transfer))
            _transfers[reference] = transfer with { Status = "success" };
    }
}

/// <summary>Paystack (or the fake gateway) is the only place a rider payout transfer is created.</summary>
internal sealed class RiderPayoutTransfers(GatewayRegistry gateways, IDbConnectionFactory db) : IRiderPayoutTransfers
{
    /// <summary>The provider a payout reference was started on if we know it (it stays there after a switch), otherwise the active one.</summary>
    private async Task<IPaymentGateway> GatewayForAsync(string reference, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var name = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT gateway FROM payments.payout_transfer WHERE reference = @reference", new { reference }, cancellationToken: ct));
        return name is null ? gateways.Active : gateways.Get(name);
    }

    public async Task<PayoutTransferResult?> FindAsync(string reference, CancellationToken ct)
    {
        var gateway = await GatewayForAsync(reference, ct);
        var found = await gateway.FindTransferAsync(reference, ct);
        return found is null ? null : Map(found, expectedAmount: null);
    }

    public async Task<PayoutTransferResult> SendOrVerifyAsync(string reference, long amountKobo, string recipientCode, CancellationToken ct)
    {
        var gateway = await GatewayForAsync(reference, ct);
        var found = await gateway.FindTransferAsync(reference, ct);
        if (found is not null) return Map(found, amountKobo);
        // Remember which provider this payout goes through before asking it, so a later look-up (or a retry after a switch) asks the same one.
        await using (var conn = await db.OpenAsync(ct))
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO payments.payout_transfer (reference, gateway) VALUES (@reference, @gw) ON CONFLICT (reference) DO NOTHING",
                new { reference, gw = gateway.Name }, cancellationToken: ct));
        try
        {
            return Map(await gateway.StartTransferAsync(reference, amountKobo, recipientCode, ct), amountKobo);
        }
        catch (PaymentGatewayException ex) when (!ex.Transient)
        {
            found = await gateway.FindTransferAsync(reference, ct);
            if (found is not null) return Map(found, amountKobo);
            return new PayoutTransferResult("failed", null, null, ex.Message);
        }
    }

    internal static PayoutTransferResult Map(ProviderTransfer transfer, long? expectedAmount)
    {
        if (transfer.Status == "success" && expectedAmount is not null && transfer.AmountKobo != expectedAmount)
            return new PayoutTransferResult("failed", transfer.AmountKobo, transfer.ProviderReference,
                "The payment provider reported a different amount, so this payout was not marked paid.");
        var status = transfer.Status switch
        {
            "success" => "paid",
            "failed" or "reversed" or "abandoned" or "blocked" => "failed",
            _ => "pending"
        };
        return new PayoutTransferResult(status, transfer.AmountKobo, transfer.ProviderReference,
            status == "failed" ? $"Provider status: {transfer.Status}" : null);
    }
}

/// <summary>Bank lookups and payout recipients for other modules, through whichever gateway is configured.</summary>
internal sealed class BankAccounts(IPaymentGateway gateway, IDbConnectionFactory db, IOptions<HealthMarket.BuildingBlocks.DeploymentOptions>? deployment = null) : IBankAccounts
{
    /// <summary>Flutterwave's recipient codes start RCP_flw (see FlutterwaveGateway); Paystack's and the fake gateway's do not.</summary>
    public bool IsUsableRecipient(string recipientCode) =>
        gateway.Name switch
        {
            "flutterwave" => recipientCode.StartsWith("RCP_flw", StringComparison.Ordinal),
            "paystack" => !recipientCode.StartsWith("RCP_flw", StringComparison.Ordinal) && !recipientCode.StartsWith("RCP_fake", StringComparison.Ordinal),
            _ => true
        };

    private static readonly SemaphoreSlim Gate = new(1, 1);
    // Bank codes differ between providers, so each provider has its own list.
    private static readonly Dictionary<string, (IReadOnlyList<Bank> Banks, DateTimeOffset LoadedAt)> Cache = [];

    public async Task<IReadOnlyList<Bank>> ListBanksAsync(CancellationToken ct)
    {
        var key = gateway.Name;
        if (Fresh(key) is { } early) return early;
        await Gate.WaitAsync(ct);
        try
        {
            if (Fresh(key) is { } cached) return cached;
            var banks = await gateway.ListBanksAsync(ct);
            lock (Cache) Cache[key] = (banks, DateTimeOffset.UtcNow);
            return banks;
        }
        finally { Gate.Release(); }
    }

    private static IReadOnlyList<Bank>? Fresh(string key)
    {
        lock (Cache)
            return Cache.TryGetValue(key, out var c) && DateTimeOffset.UtcNow - c.LoadedAt < TimeSpan.FromHours(24) ? c.Banks : null;
    }

    public Task<string> ResolveAccountNameAsync(string bankCode, string accountNumber, CancellationToken ct) => gateway.ResolveAccountAsync(bankCode, accountNumber, ct);

    public Task<string> CreateRecipientAsync(string accountName, string bankCode, string accountNumber, CancellationToken ct) =>
        gateway.CreateRecipientAsync(accountName, bankCode, accountNumber, ct);

    public async Task<PayoutSubaccount> SaveSubaccountAsync(string vendorKind, string? existingCode, string businessName, string bankCode, string accountNumber,
        string? contactName, string? contactPhone, CancellationToken ct)
    {
        var bps = 0;
        if (deployment?.Value.IsCommons != true || deployment.Value.ChargeVendorCommissionInCommons)
        {
            await using var conn = await db.OpenAsync(ct);
            bps = await conn.ExecuteScalarAsync<int?>(new CommandDefinition("""
                SELECT rate_bps FROM payments.commission_rule WHERE vendor_kind = @vendorKind AND vendor_id IS NULL AND effective_from <= now() AND (effective_to IS NULL OR effective_to > now())
                ORDER BY effective_from DESC LIMIT 1
                """, new { vendorKind }, cancellationToken: ct)) ?? 0;
        }
        return await gateway.SaveSubaccountAsync(existingCode, businessName, bankCode, accountNumber, bps / 100m, contactName, contactPhone, ct);
    }

    public Task DeactivateSubaccountAsync(string subaccountCode, CancellationToken ct) => gateway.SetSubaccountActiveAsync(subaccountCode, false, ct);
}
