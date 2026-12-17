using Dapper;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HealthMarket.Modules.Payments;

public sealed record SwitchProvider(string Provider, bool Confirm);

public sealed record ProviderOption(string Name, string Label);

public sealed record SaveKeys(string SecretKey, string? WebhookHash);

/// <param name="KeyHint">The last four characters of the key in use ("…a1b2"), never the key.</param>
/// <param name="Source">"database" when the admin saved it in the console, "server" when it comes from the server's settings.</param>
public sealed record ProviderDetail(string Name, string Label, bool Configured, string? Source, string? KeyHint, string? Mode, bool NeedsWebhookSecret, bool HasWebhookSecret,
                                    string WebhookUrl, DateTimeOffset? KeysChangedAt);

/// <param name="OpenCheckouts">Checkouts started in the last half hour that nobody has finished yet. They still complete on the provider they started with.</param>
/// <param name="RefundsInProgress">Refunds already sent to a provider and not yet confirmed. They finish on the provider that took the money.</param>
/// <param name="VendorsToRelink">Saved vendor payout accounts whose split subaccount belongs to another provider.</param>
public sealed record ProviderState(string Active, string ActiveLabel, IReadOnlyList<ProviderOption> Configured, bool CanSwitch, DateTimeOffset? ChangedAt,
                                   int OpenCheckouts, int RefundsInProgress, int VendorsToRelink, IReadOnlyList<ProviderDetail> Providers);

/// <summary>The platform admin chooses which payment provider takes new payments and pays out, and re-links vendors after a switch.</summary>
internal static class ProviderAdmin
{
    private static string Label(string name) => name switch
    {
        "paystack" => "Paystack",
        "flutterwave" => "Flutterwave",
        "program" => "Program / zero-fee settlement",
        "fake" => "Test gateway (no real money)",
        _ => name
    };

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/admin/payments/provider").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);

        g.MapGet("/", async (HttpRequest http, GatewayRegistry gateways, ProviderCredentials credentials, IDbConnectionFactory db, CancellationToken ct) => Results.Ok(await StateAsync(http, gateways, credentials, db, ct)))
            .WithSummary("Which payment provider is on, which can be chosen, and what a switch would leave behind");

        g.MapPut("/", async (SwitchProvider req, HttpRequest http, ICurrentUser me, GatewayRegistry gateways, ProviderCredentials credentials, ActiveProvider active, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (!gateways.Configured.Contains(req.Provider))
                return Error.Validation("provider_not_set_up", $"{Label(req.Provider)} is not set up on this server. Its keys have to be added to the server's settings first.").ToProblem();
            if (!req.Confirm) return Error.Validation("confirm_required", "Confirm that you understand what switching does.").ToProblem();
            if (req.Provider == gateways.ActiveName) return Error.Conflict("already_active", $"{Label(req.Provider)} is already the active provider.").ToProblem();

            var from = gateways.ActiveName;
            await active.SetAsync(req.Provider, me.Id, ct);
            await using (var conn = await db.OpenAsync(ct))
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "payments.provider_switched", "payments", "provider", After: new { from, to = req.Provider }), ct);
                await tx.CommitAsync(ct);
            }
            return Results.Ok(await StateAsync(http, gateways, credentials, db, ct));
        }).WithSummary("Switch the payment provider. New payments, payouts and vendor accounts use it at once; money already in motion stays with its provider");

        g.MapPut("/{name}/keys", async (string name, SaveKeys req, HttpRequest http, ICurrentUser me, GatewayRegistry gateways, ProviderCredentials credentials, IHttpClientFactory clients,
            Microsoft.Extensions.Options.IOptions<PaymentsOptions> options, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (name is not ("paystack" or "flutterwave")) return Results.NotFound();
            var secret = (req.SecretKey ?? "").Trim();
            if (!ProviderCredentials.ValidKey(name, secret))
                return Error.Validation("key_format", name == "paystack" ? "That does not look like a Paystack secret key. It starts with sk_test_ or sk_live_." : "That does not look like a Flutterwave secret key. It starts with FLWSECK.").ToProblem();
            var hash = string.IsNullOrWhiteSpace(req.WebhookHash) ? null : req.WebhookHash.Trim();
            if (name == "flutterwave")
            {
                if (hash is not null && hash.Length < 16) return Error.Validation("webhook_secret_short", "The webhook secret hash must be at least 16 characters. Use a long random value and enter the same one on the Flutterwave dashboard.").ToProblem();
                if (hash is null && credentials.WebhookHash("flutterwave").Length < 16) return Error.Validation("webhook_secret_required", "Flutterwave needs a webhook secret hash (at least 16 characters). Enter the same value on the Flutterwave dashboard under Settings → Webhooks.").ToProblem();
            }

            // Ask the provider whether it accepts the key before anything is saved: a wrong key would otherwise break every payment.
            switch (await ProbeAsync(clients, options.Value, name, secret, ct))
            {
                case Probe.Rejected: return Error.Validation("key_rejected", $"{Label(name)} did not accept this key. Check that you copied the secret key (not the public key) and that it is for the right account.").ToProblem();
                case Probe.Unreachable: return Error.Unavailable("provider_unreachable", $"We could not reach {Label(name)} to check the key just now, so nothing was saved. Try again in a moment.").ToProblem();
            }

            await credentials.SaveAsync(name, secret, hash, me.Id, ct);
            await using (var conn = await db.OpenAsync(ct))
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "payments.provider_keys_saved", "payments", name,
                    After: new { provider = name, keyHint = "…" + secret[^4..], mode = ProviderCredentials.ModeOf(name, secret), webhookSecretChanged = hash is not null }), ct);
                await tx.CommitAsync(ct);
            }
            return Results.Ok(await StateAsync(http, gateways, credentials, db, ct));
        }).WithSummary("Save a provider's API keys (encrypted). The provider is asked to accept the key first");

        g.MapDelete("/{name}/keys", async (string name, HttpRequest http, ICurrentUser me, GatewayRegistry gateways, ProviderCredentials credentials,
            Microsoft.Extensions.Options.IOptions<PaymentsOptions> options, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (name is not ("paystack" or "flutterwave")) return Results.NotFound();
            var info = credentials.Describe(name);
            if (info is not { Source: "database" }) return Error.Conflict("no_saved_keys", "No keys were saved in the console for this provider.").ToProblem();
            // Never leave the provider that is switched on without keys.
            var serverKey = name == "paystack" ? options.Value.PaystackSecretKey : options.Value.FlutterwaveSecretKey;
            var serverHash = name == "flutterwave" ? options.Value.FlutterwaveWebhookHash : "";
            var fallbackWorks = ProviderCredentials.ValidKey(name, serverKey) && (name != "flutterwave" || serverHash.Length >= 16);
            if (gateways.ActiveName == name && !fallbackWorks)
                return Error.Conflict("provider_is_active", $"{Label(name)} is the payment provider that is on. Switch to the other provider before removing its keys.").ToProblem();
            await credentials.RemoveAsync(name, ct);
            await using (var conn = await db.OpenAsync(ct))
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "payments.provider_keys_removed", "payments", name, After: new { provider = name, keyHint = info.KeyHint }), ct);
                await tx.CommitAsync(ct);
            }
            return Results.Ok(await StateAsync(http, gateways, credentials, db, ct));
        }).WithSummary("Remove the keys saved in the console (the server's own settings, if any, are used again)");

        g.MapPost("/relink-vendors", async (ICurrentUser me, GatewayRegistry gateways, IBankAccounts banks, IUserDirectory users, IFieldEncryption crypto, IAuditLog audit,
            IDbConnectionFactory db, CancellationToken ct) =>
        {
            var provider = gateways.ActiveName;
            var result = await VendorPayouts.RelinkAllAsync(db, banks, users, crypto, audit, me.Id, code => Subaccounts.UsableBy(provider, code) is not null, ct);
            return Results.Ok(result);
        }).WithSummary("Recreate vendors' split subaccounts at the active provider, from the bank accounts they already confirmed");
    }

    private enum Probe { Accepted, Rejected, Unreachable }

    /// <summary>A harmless read (the bank list) with the key the admin typed, to see whether the provider accepts it.</summary>
    private static async Task<Probe> ProbeAsync(IHttpClientFactory clients, PaymentsOptions o, string provider, string key, CancellationToken ct)
    {
        var url = provider == "paystack" ? o.PaystackBaseUrl.TrimEnd('/') + "/bank?country=nigeria&perPage=1" : o.FlutterwaveBaseUrl.TrimEnd('/') + "/banks/NG";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            using var res = await clients.CreateClient("keyprobe").SendAsync(request, ct);
            if (res.IsSuccessStatusCode) return Probe.Accepted;
            return (int)res.StatusCode is 401 or 403 ? Probe.Rejected : Probe.Unreachable;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return Probe.Unreachable; }
    }

    private static async Task<ProviderState> StateAsync(HttpRequest http, GatewayRegistry gateways, ProviderCredentials credentials, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var changedAt = await conn.ExecuteScalarAsync<DateTimeOffset?>(new CommandDefinition("SELECT updated_at FROM payments.setting WHERE key = @key", new { key = ActiveProvider.SettingKey }, cancellationToken: ct));
        var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::int FROM payments.payment WHERE status = 'initialized' AND created_at > now() - interval '30 minutes'", cancellationToken: ct));
        var refunds = await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT count(*)::int FROM payments.refund WHERE status IN ('requested', 'processing')", cancellationToken: ct));
        var relink = await VendorPayouts.CountNeedingRelinkAsync(db, Subaccounts.Prefix(gateways.ActiveName), ct);
        var configured = gateways.Configured.Select(n => new ProviderOption(n, Label(n))).ToList();
        var details = ProviderCredentials.Providers.Select(n =>
        {
            var info = credentials.Describe(n);
            return new ProviderDetail(n, Label(n), credentials.IsConfigured(n), info?.Source, info?.KeyHint, info?.Mode, n == "flutterwave", info?.HasWebhookSecret ?? false,
                $"{http.Scheme}://{http.Host}/api/v1/webhooks/{n}", info?.UpdatedAt);
        }).ToList();
        return new ProviderState(gateways.ActiveName, Label(gateways.ActiveName), configured, configured.Count > 1, changedAt, open, refunds, relink, details);
    }
}
