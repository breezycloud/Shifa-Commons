using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Payments;

/// <summary>
/// Where Paystack sends the customer's browser after checkout (<c>Payments:CallbackUrl</c>) and after a bank approval
/// (<c>Payments:MandateCallbackUrl</c>). A plain page: it says what happened and points back to the app. The payment is
/// confirmed by the webhook; if that has not arrived yet, this page asks the provider, which is the source of truth.
/// </summary>
internal static partial class ReturnPages
{
    private const int MaxChecks = 10;   // about 30 seconds of "confirming" before it tells the customer to go back to the app

    [GeneratedRegex("^[A-Za-z0-9_-]{6,80}$")]
    private static partial Regex ReferenceShape();

    private sealed record PaymentRow(string Status, string PayableKind, long AmountKobo);

    public static void MapReturnPages(this IEndpointRouteBuilder api)
    {
        api.MapGet("/payments/return", PaymentReturn).AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Search).ExcludeFromDescription();
        api.MapGet("/payments/mandate-return", MandateReturn).AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Search).ExcludeFromDescription();
    }

    private static async Task<IResult> PaymentReturn(
        string? reference, string? trxref, string? tx_ref, int? n, HttpContext http, IDbConnectionFactory db, ChargeProcessor charges,
        IOptions<PaymentsOptions> options, IConfiguration config, ILogger<PaymentsOptions> log, CancellationToken ct)
    {
        var brand = Brand(config);
        var appUrl = SafeAppUrl(options.Value.ReturnAppUrl);
        var reff = reference ?? trxref ?? tx_ref;   // Paystack sends reference/trxref, Flutterwave tx_ref
        if (reff is null || !ReferenceShape().IsMatch(reff))
            return Html(http, StatusCodes.Status400BadRequest, new Page(brand, "We could not read this link", "Go back to the app to see your payment.", Tone.Problem, appUrl));

        PaymentRow? row;
        await using (var conn = await db.OpenAsync(ct))
            row = await conn.QuerySingleOrDefaultAsync<PaymentRow>(new CommandDefinition(
                "SELECT status, payable_kind AS PayableKind, amount_kobo AS AmountKobo FROM payments.payment WHERE reference = @reff", new { reff }, cancellationToken: ct));
        if (row is null)
            return Html(http, StatusCodes.Status404NotFound, new Page(brand, "We could not find this payment", "Go back to the app to check it.", Tone.Problem, appUrl));

        var status = row.Status;
        if (status == "initialized")
        {
            try { status = await charges.ReconcileAsync(reff, null, ct); }   // the webhook may be a few seconds behind
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Return page could not re-check {Reference}", reff); }
        }

        var what = row.PayableKind switch { "consult" => "your consultation", "lab" => "your lab booking", _ => "your order" };
        var amount = Naira(row.AmountKobo);
        var checks = Math.Clamp(n ?? 0, 0, MaxChecks);
        return status switch
        {
            "succeeded" => Html(http, 200, new Page(brand, "Payment received", $"{amount} paid for {what}. Go back to the app to follow it.", Tone.Good, appUrl)),
            "failed" => Html(http, 200, new Page(brand, "The payment did not go through", $"You have not been charged for {what}. Go back to the app to try again.", Tone.Problem, appUrl)),
            "refunded" or "partially_refunded" => Html(http, 200, new Page(brand, "This payment was refunded", $"{amount} for {what}. Go back to the app for the details.", Tone.Neutral, appUrl)),
            _ when checks < MaxChecks => Html(http, 200, new Page(brand, "Confirming your payment…", "This usually takes a few seconds. Keep this page open.", Tone.Waiting, appUrl,
                RefreshTo: $"return?reference={Uri.EscapeDataString(reff)}&n={checks + 1}")),
            _ => Html(http, 200, new Page(brand, "We have not received your payment yet", $"If you paid, {what} updates in the app as soon as the bank confirms. If you did not finish paying, go back to the app to try again.", Tone.Waiting, appUrl)),
        };
    }

    private static async Task<IResult> MandateReturn(
        string? reference, string? trxref, HttpContext http, Mandates mandates, IOptions<PaymentsOptions> options, IConfiguration config,
        ILogger<PaymentsOptions> log, CancellationToken ct)
    {
        var brand = Brand(config);
        var appUrl = SafeAppUrl(options.Value.ReturnAppUrl);
        var reff = reference ?? trxref;
        if (reff is not null && ReferenceShape().IsMatch(reff))
        {
            try { await mandates.ActivateIfApprovedAsync(reff, ct); }   // idempotent; the webhook does the same
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Return page could not re-check mandate {Reference}", reff); }
        }
        return Html(http, 200, new Page(brand, "Thank you", "Your bank is confirming your approval. Go back to the app: your account shows as ready once the bank has confirmed.", Tone.Good, appUrl));
    }

    private static string Brand(IConfiguration config) => config["Notifications:BrandName"] is { Length: > 0 } b ? b : "Shifa";

    private static string Naira(long kobo) =>
        "₦" + (kobo % 100 == 0 ? (kobo / 100).ToString("N0", CultureInfo.InvariantCulture) : (kobo / 100m).ToString("N2", CultureInfo.InvariantCulture));

    /// <summary>The "Back to the app" link is shown only for a web address or an app link, never script or data URLs.</summary>
    internal static string? SafeAppUrl(string? configured)
    {
        var link = configured?.Trim();
        if (string.IsNullOrEmpty(link) || !Uri.TryCreate(link, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme is "javascript" or "data" or "vbscript" or "file" or "blob" ? null : link;   // as configured: the page HTML-encodes it
    }

    private enum Tone { Good, Waiting, Neutral, Problem }

    private sealed record Page(string Brand, string Heading, string Message, Tone Tone, string? AppUrl, string? RefreshTo = null);

    private static IResult Html(HttpContext http, int status, Page p)
    {
        var h = http.Response.Headers;
        h.CacheControl = "no-store";
        h["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        h["X-Content-Type-Options"] = "nosniff";
        h["Referrer-Policy"] = "no-referrer";

        string E(string s) => WebUtility.HtmlEncode(s);
        var colour = p.Tone switch { Tone.Good => "#0E7C66", Tone.Problem => "#C4252B", Tone.Waiting => "#57635E", _ => "#33413C" };
        var mark = p.Tone switch { Tone.Good => "✓", Tone.Problem => "!", Tone.Waiting => "…", _ => "i" };
        var refresh = p.RefreshTo is null ? "" : $"<meta http-equiv=\"refresh\" content=\"3;url={E(p.RefreshTo)}\">";
        var back = p.AppUrl is null ? "" : $"<p><a class=\"btn\" href=\"{E(p.AppUrl)}\">Back to {E(p.Brand)}</a></p>";
        var html = $$$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="robots" content="noindex">{{{refresh}}}
            <title>{{{E(p.Heading)}}} · {{{E(p.Brand)}}}</title>
            <style>
            :root{color-scheme:light dark}
            body{margin:0;min-height:100vh;display:grid;place-items:center;background:#F5F5F2;color:#131A17;font:16px/1.5 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif}
            main{box-sizing:border-box;width:min(92vw,420px);padding:32px 28px;background:#fff;border-radius:28px;text-align:center}
            .mark{display:grid;place-items:center;width:64px;height:64px;margin:0 auto 16px;border-radius:50%;background:{{{colour}}};color:#fff;font-size:30px;font-weight:700}
            h1{margin:0 0 8px;font-size:22px} p{margin:0 0 16px;color:#57635E} .brand{margin-top:20px;font-size:13px;color:#57635E;font-weight:600}
            .btn{display:inline-block;padding:14px 28px;border-radius:999px;background:#131A17;color:#fff;font-weight:600;text-decoration:none}
            @media (prefers-color-scheme:dark){body{background:#0E1311;color:#F1F5F3}main{background:#171F1C}p,.brand{color:#9BA7A3}.btn{background:#F1F5F3;color:#0E1311}}
            </style></head><body><main>
            <div class="mark" aria-hidden="true">{{{mark}}}</div>
            <h1>{{{E(p.Heading)}}}</h1>
            <p>{{{E(p.Message)}}}</p>
            {{{back}}}
            <div class="brand">{{{E(p.Brand)}}}</div>
            </main></body></html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }
}
