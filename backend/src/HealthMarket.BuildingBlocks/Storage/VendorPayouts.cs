using System.Collections.Concurrent;
using System.Data;
using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.BuildingBlocks.Text;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace HealthMarket.BuildingBlocks.Storage;

public sealed record PayoutCheck(string BankCode, string AccountNumber);
public sealed record PayoutCheckResult(string AccountName, bool NameMatches);
public sealed record SavePayout(string BankCode, string AccountNumber, string AccountName);

/// <param name="Settling">Payments for this vendor settle straight to this account. False while the name is waiting for operations to look at it.</param>
public sealed record VendorPayoutDto(string BankName, string AccountLast4, string AccountName, bool NameMatches, bool Settling, DateTimeOffset VerifiedAt);

internal sealed class PayoutCheckValidator : AbstractValidator<PayoutCheck>
{
    public PayoutCheckValidator()
    {
        RuleFor(x => x.BankCode).NotEmpty().Matches("^[0-9]{2,6}$").WithMessage("Choose the bank.");
        RuleFor(x => x.AccountNumber).Matches("^[0-9]{10}$").WithMessage("A Nigerian bank account number has 10 digits.");
    }
}

internal sealed class SavePayoutValidator : AbstractValidator<SavePayout>
{
    public SavePayoutValidator()
    {
        RuleFor(x => x.BankCode).NotEmpty().Matches("^[0-9]{2,6}$").WithMessage("Choose the bank.");
        RuleFor(x => x.AccountNumber).Matches("^[0-9]{10}$").WithMessage("A Nigerian bank account number has 10 digits.");
        RuleFor(x => x.AccountName).NotEmpty().MaximumLength(120);
    }
}

/// <summary>What each module tells the shared payout endpoints about its own vendor.</summary>
/// <param name="Resolve">Whether the signed-in person owns the vendor named in the route, and its id.</param>
/// <param name="Profile">The vendor's trading name and the user who owns it, or null.</param>
/// <param name="SetSubaccount">Writes the subaccount code payments read (null stops settling to a vendor account), inside the caller's transaction.</param>
public sealed record VendorPayoutHooks(
    ResolveDocumentOwner Resolve,
    Func<IDbConnection, Guid, CancellationToken, Task<(string Name, Guid OwnerUserId)?>> Profile,
    Func<IDbConnection, IDbTransaction, Guid, string?, CancellationToken, Task> SetSubaccount);

/// <summary>
/// Vendors (pharmacies, labs, doctors) enter their own payout account. The bank is asked who owns it, the owner confirms, and the payment
/// provider's split subaccount is created from it (Paystack: POST /subaccount, then PUT /subaccount/{code} for changes). From then on every
/// payment for that vendor settles to it, minus Shifa's commission. A name that does not look like the vendor's is held for operations to
/// accept before any money is sent there.
/// </summary>
public sealed record RelinkFailure(string Kind, Guid Id, string Message);
public sealed record RelinkResult(int Relinked, int AlreadyCurrent, IReadOnlyList<RelinkFailure> Failed);

public static class VendorPayouts
{
    private const int ChecksPerHour = 5;

    /// <summary>The module hooks for each kind of vendor, filled in as the modules map their endpoints; used to re-link accounts after a provider switch.</summary>
    private static readonly ConcurrentDictionary<string, VendorPayoutHooks> Kinds = new();

    /// <summary>How many saved payout accounts carry a subaccount that the given provider's code prefix does not fit (so need re-linking).</summary>
    public static async Task<int> CountNeedingRelinkAsync(IDbConnectionFactory db, string? codePrefix, CancellationToken ct)
    {
        if (codePrefix is null) return 0;
        await using var conn = await db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::int FROM platform.vendor_payout_account WHERE left(subaccount_code, length(@codePrefix)) <> @codePrefix OR subaccount_code LIKE 'ACCT\\_fake%'", new { codePrefix }, cancellationToken: ct));
    }

    /// <summary>
    /// After a provider switch, vendors' split subaccounts belong to the old provider. This recreates each one at the active provider
    /// from the bank account the vendor already confirmed (kept encrypted), and points payments at the new subaccount. A vendor whose
    /// account name was never accepted stays held, as before. One vendor failing does not stop the rest.
    /// </summary>
    public static async Task<RelinkResult> RelinkAllAsync(IDbConnectionFactory db, IBankAccounts banks, IUserDirectory users, IFieldEncryption crypto, IAuditLog audit,
        Guid adminId, Func<string, bool> currentCode, CancellationToken ct)
    {
        List<(string Kind, Guid Id, string BankCode, byte[] Enc, string Code, bool Settling)> rows;
        await using (var read = await db.OpenAsync(ct))
            rows = (await read.QueryAsync<(string Kind, Guid Id, string BankCode, byte[] Enc, string Code, bool Settling)>(new CommandDefinition("""
                SELECT owner_kind, owner_id, bank_code, account_enc, subaccount_code, (name_matches OR name_accepted_at IS NOT NULL) AS settling
                FROM platform.vendor_payout_account ORDER BY owner_kind, verified_at
                """, cancellationToken: ct))).AsList();

        int relinked = 0, current = 0;
        var failed = new List<RelinkFailure>();
        foreach (var r in rows)
        {
            if (currentCode(r.Code)) { current++; continue; }
            try
            {
                if (!Kinds.TryGetValue(r.Kind, out var hooks)) throw new InvalidOperationException($"No payout set-up for {r.Kind}.");
                await using var conn = await db.OpenAsync(ct);
                var profile = await hooks.Profile(conn, r.Id, ct) ?? throw new InvalidOperationException("The vendor no longer exists.");
                var contact = await users.GetContactAsync(profile.OwnerUserId, ct);
                var sub = await banks.SaveSubaccountAsync(r.Kind, null, profile.Name, r.BankCode, crypto.Decrypt(r.Enc), contact?.FullName, contact?.PhoneE164, ct);
                await using var tx = await conn.BeginTransactionAsync(ct);
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE platform.vendor_payout_account SET subaccount_code = @code, updated_at = now() WHERE owner_kind = @Kind AND owner_id = @Id",
                    new { code = sub.Code, r.Kind, r.Id }, tx, cancellationToken: ct));
                await hooks.SetSubaccount(conn, tx, r.Id, r.Settling ? sub.Code : null, ct);
                await audit.WriteAsync(conn, tx, new AuditEntry(adminId, $"{r.Kind}.payout_account_relinked", r.Kind, r.Id.ToString(), After: new { subaccount = sub.Code, settling = r.Settling }), ct);
                await tx.CommitAsync(ct);
                relinked++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(new RelinkFailure(r.Kind, r.Id, ex.Message));
            }
        }
        return new RelinkResult(relinked, current, failed);
    }

    public static void MapVendorPayouts(this IEndpointRouteBuilder api, string ownerKind, string prefix, VendorPayoutHooks hooks)
    {
        Kinds[ownerKind] = hooks;
        var g = api.MapGroup($"{prefix}/payout-account").WithTags(Tags.Partner).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapGet("/banks", async (HttpContext http, ICurrentUser me, IDbConnectionFactory db, IBankAccounts banks, CancellationToken ct) =>
        {
            if (await hooks.Resolve(me, http, db, ct) is null) return HttpResults.NotFound();
            try { return HttpResults.Ok(await banks.ListBanksAsync(ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Unavailable(); }
        }).WithSummary("Banks a payout can go to");

        g.MapGet("/", async (HttpContext http, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (await hooks.Resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            await using var conn = await db.OpenAsync(ct);
            var dto = await conn.QuerySingleOrDefaultAsync<VendorPayoutDto>(new CommandDefinition("""
                SELECT bank_name, account_last4, account_name, name_matches, (name_matches OR name_accepted_at IS NOT NULL) AS settling, verified_at
                FROM platform.vendor_payout_account WHERE owner_kind = @ownerKind AND owner_id = @ownerId
                """, new { ownerKind, ownerId }, cancellationToken: ct));
            return dto is null ? HttpResults.NotFound() : HttpResults.Ok(dto);
        }).WithSummary("The payout account on file (never the full number)");

        g.MapPost("/check", async (PayoutCheck req, HttpContext http, ICurrentUser me, IDbConnectionFactory db, IBankAccounts banks, IUserDirectory users, CancellationToken ct) =>
        {
            if (await hooks.Resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            await using var conn = await db.OpenAsync(ct);
            var recent = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*)::int FROM platform.vendor_payout_check WHERE owner_kind = @ownerKind AND owner_id = @ownerId AND at > now() - interval '1 hour'",
                new { ownerKind, ownerId }, cancellationToken: ct));
            if (recent >= ChecksPerHour) return Error.Conflict("too_many_checks", "Several accounts were checked in the last hour. Try again later or ask operations to help.").ToProblem();
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO platform.vendor_payout_check (owner_kind, owner_id) VALUES (@ownerKind, @ownerId)", new { ownerKind, ownerId }, cancellationToken: ct));
            try
            {
                var name = await banks.ResolveAccountNameAsync(req.BankCode, req.AccountNumber, ct);
                return HttpResults.Ok(new PayoutCheckResult(name, await MatchesAsync(conn, hooks, users, ownerId, name, ct)));
            }
            catch (BankAccountException ex) { return Error.Validation("account_not_found", ex.Message).ToProblem(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Unavailable(); }
        }).Validate<PayoutCheck>().WithSummary("Ask the bank whose account this is, so the owner can confirm it before saving");

        g.MapPut("/", async (SavePayout req, HttpContext http, ICurrentUser me, IDbConnectionFactory db, IBankAccounts banks, IUserDirectory users, IFieldEncryption crypto,
            IAuditLog audit, CancellationToken ct) =>
        {
            if (await hooks.Resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            await using var conn = await db.OpenAsync(ct);
            var profile = await hooks.Profile(conn, ownerId, ct);
            if (profile is null) return HttpResults.NotFound();
            var existing = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT subaccount_code FROM platform.vendor_payout_account WHERE owner_kind = @ownerKind AND owner_id = @ownerId", new { ownerKind, ownerId }, cancellationToken: ct));

            string accountName, bankName;
            PayoutSubaccount sub;
            try
            {
                // Ask again: what is saved is what the bank says, not what the app sent.
                accountName = await banks.ResolveAccountNameAsync(req.BankCode, req.AccountNumber, ct);
                if (!string.Equals(string.Join(' ', NameMatch.Words(accountName)), string.Join(' ', NameMatch.Words(req.AccountName)), StringComparison.Ordinal))
                    return Error.Conflict("name_changed", "The bank now shows a different account name. Check the account again.").ToProblem();
                bankName = (await banks.ListBanksAsync(ct)).FirstOrDefault(b => b.Code == req.BankCode)?.Name ?? "Bank " + req.BankCode;
                var contact = await users.GetContactAsync(profile.Value.OwnerUserId, ct);
                sub = await banks.SaveSubaccountAsync(ownerKind, existing, profile.Value.Name, req.BankCode, req.AccountNumber, contact?.FullName, contact?.PhoneE164, ct);
            }
            catch (BankAccountException ex) { return Error.Validation("account_not_accepted", ex.Message).ToProblem(); }
            catch (PayoutSetupUnavailableException ex) { return Error.Unavailable("payout_setup_unavailable", ex.Message).ToProblem(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Unavailable(); }

            var matches = await MatchesAsync(conn, hooks, users, ownerId, accountName, ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO platform.vendor_payout_account (owner_kind, owner_id, bank_code, bank_name, account_enc, account_last4, account_name, subaccount_code, name_matches)
                VALUES (@ownerKind, @ownerId, @BankCode, @bankName, @encrypted, @last4, @accountName, @code, @matches)
                ON CONFLICT (owner_kind, owner_id) DO UPDATE SET bank_code = EXCLUDED.bank_code, bank_name = EXCLUDED.bank_name, account_enc = EXCLUDED.account_enc,
                    account_last4 = EXCLUDED.account_last4, account_name = EXCLUDED.account_name, subaccount_code = EXCLUDED.subaccount_code, name_matches = EXCLUDED.name_matches,
                    name_accepted_by = NULL, name_accepted_at = NULL, verified_at = now(), updated_at = now()
                """, new { ownerKind, ownerId, req.BankCode, bankName, encrypted = crypto.Encrypt(req.AccountNumber), last4 = req.AccountNumber[^4..], accountName, code = sub.Code, matches }, tx, cancellationToken: ct));
            // Money only goes to a name that looks like the vendor's, or one operations has accepted.
            await hooks.SetSubaccount(conn, tx, ownerId, matches ? sub.Code : null, ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, $"{ownerKind}.payout_account_saved", ownerKind, ownerId.ToString(),
                After: new { bankName, last4 = req.AccountNumber[^4..], accountName, matches, subaccount = sub.Code }), ct);
            await tx.CommitAsync(ct);
            return HttpResults.Ok(new VendorPayoutDto(bankName, req.AccountNumber[^4..], accountName, matches, matches, DateTimeOffset.UtcNow));
        }).Validate<SavePayout>().WithSummary("Save the confirmed account: creates or updates the provider's split subaccount");

        g.MapDelete("/", async (HttpContext http, ICurrentUser me, IDbConnectionFactory db, IBankAccounts banks, IAuditLog audit, CancellationToken ct) =>
        {
            if (await hooks.Resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            await using var conn = await db.OpenAsync(ct);
            var code = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT subaccount_code FROM platform.vendor_payout_account WHERE owner_kind = @ownerKind AND owner_id = @ownerId", new { ownerKind, ownerId }, cancellationToken: ct));
            if (code is null) return HttpResults.NoContent();
            try { await banks.DeactivateSubaccountAsync(code, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Unavailable(); }
            await using var tx = await conn.BeginTransactionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM platform.vendor_payout_account WHERE owner_kind = @ownerKind AND owner_id = @ownerId", new { ownerKind, ownerId }, tx, cancellationToken: ct));
            await hooks.SetSubaccount(conn, tx, ownerId, null, ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, $"{ownerKind}.payout_account_removed", ownerKind, ownerId.ToString(), After: new { subaccount = code }), ct);
            await tx.CommitAsync(ct);
            return HttpResults.NoContent();
        }).WithSummary("Remove the payout account: payments settle to Shifa until another is added");
    }

    /// <summary>Operations clears a payout account whose name does not look like the vendor's, so payments start settling to it.</summary>
    public static void MapVendorPayoutAdmin(this IEndpointRouteBuilder api, string ownerKind, string adminPrefix, VendorPayoutHooks hooks)
    {
        var g = api.MapGroup($"{adminPrefix}/{{id:guid}}/payout-account").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);

        g.MapPost("/accept-name", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = await conn.QuerySingleOrDefaultAsync<(string Code, string AccountName)?>(new CommandDefinition("""
                UPDATE platform.vendor_payout_account SET name_accepted_by = @me, name_accepted_at = now()
                WHERE owner_kind = @ownerKind AND owner_id = @id AND NOT name_matches AND name_accepted_at IS NULL
                RETURNING subaccount_code, account_name
                """, new { ownerKind, id, me = me.Id }, tx, cancellationToken: ct));
            if (row is null) return Error.Conflict("nothing_to_accept", "There is no payout account waiting for its name to be accepted.").ToProblem();
            await hooks.SetSubaccount(conn, tx, id, row.Value.Code, ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, $"{ownerKind}.payout_name_accepted", ownerKind, id.ToString(), After: new { row.Value.AccountName }), ct);
            await tx.CommitAsync(ct);
            return HttpResults.NoContent();
        }).WithSummary("Accept the account name even though it differs from the vendor's; payments then settle to it");
    }

    /// <summary>SQL for the admin queues: one text column describing the payout account, or null. Used as <c>{SummarySql} AS payout_summary</c>.</summary>
    public static string SummarySql(string ownerKind, string idColumn) => $"""
        (SELECT CASE WHEN a.name_matches OR a.name_accepted_at IS NOT NULL THEN 'ok' ELSE 'check' END || '|' || a.bank_name || '|' || a.account_last4 || '|' || a.account_name
         FROM platform.vendor_payout_account a WHERE a.owner_kind = '{ownerKind}' AND a.owner_id = {idColumn})
        """;

    private static async Task<bool> MatchesAsync(IDbConnection conn, VendorPayoutHooks hooks, IUserDirectory users, Guid ownerId, string accountName, CancellationToken ct)
    {
        var profile = await hooks.Profile(conn, ownerId, ct);
        if (profile is null) return false;
        var person = (await users.GetContactAsync(profile.Value.OwnerUserId, ct))?.FullName;
        return NameMatch.Matches([profile.Value.Name, person], accountName);
    }

    private static IResult Unavailable() =>
        Error.Unavailable("bank_unavailable", "We could not reach the bank service just now. Please try again in a moment.").ToProblem();
}
