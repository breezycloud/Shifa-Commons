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

namespace HealthMarket.Modules.Delivery;

public sealed record BankCheck(string BankCode, string AccountNumber);
public sealed record BankCheckResult(string AccountName, bool NameMatches);
public sealed record SaveBank(string BankCode, string AccountNumber, string AccountName);
/// <param name="Usable">False when the account was saved for a payment provider that is no longer on: the rider adds it again.</param>
public sealed record RiderBankDto(string BankName, string AccountLast4, string AccountName, bool NameMatches, DateTimeOffset VerifiedAt, bool Usable = true);

internal sealed class BankCheckValidator : AbstractValidator<BankCheck>
{
    public BankCheckValidator()
    {
        RuleFor(x => x.BankCode).NotEmpty().Matches("^[0-9]{2,6}$").WithMessage("Choose your bank.");
        RuleFor(x => x.AccountNumber).Matches("^[0-9]{10}$").WithMessage("A Nigerian bank account number has 10 digits.");
    }
}

internal sealed class SaveBankValidator : AbstractValidator<SaveBank>
{
    public SaveBankValidator()
    {
        RuleFor(x => x.BankCode).NotEmpty().Matches("^[0-9]{2,6}$").WithMessage("Choose your bank.");
        RuleFor(x => x.AccountNumber).Matches("^[0-9]{10}$").WithMessage("A Nigerian bank account number has 10 digits.");
        RuleFor(x => x.AccountName).NotEmpty().MaximumLength(120);
    }
}

/// <summary>
/// A rider enters their own payout account. The bank is asked who owns the account, the rider confirms that is their name,
/// and only then is it saved (the number encrypted, its last four digits readable) and set up as the payout recipient.
/// </summary>
internal static class RiderBankEndpoints
{
    private const int ChecksPerHour = 5;

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/rider").WithTags(Tags.Delivery).RequireAuthorization(Policies.Rider).RequireRateLimiting(RateLimitPolicies.User);

        g.MapGet("/banks", async (IBankAccounts banks, CancellationToken ct) =>
        {
            try { return Results.Ok(await banks.ListBanksAsync(ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Unavailable(); }
        }).WithSummary("Banks a payout can go to");

        g.MapGet("/bank", async (ICurrentUser me, IBankAccounts banks, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var row = await conn.QuerySingleOrDefaultAsync<(string BankName, string Last4, string AccountName, bool NameMatches, DateTimeOffset VerifiedAt, string? Recipient)?>(new CommandDefinition("""
                SELECT b.bank_name, b.account_last4, b.account_name, (b.name_matches OR b.name_accepted_at IS NOT NULL), b.verified_at, r.transfer_recipient
                FROM delivery.rider_bank b JOIN delivery.rider r ON r.user_id = b.rider_id WHERE b.rider_id = @me
                """, new { me = me.Id }, cancellationToken: ct));
            if (row is not { } x) return Results.NotFound();
            return Results.Ok(new RiderBankDto(x.BankName, x.Last4, x.AccountName, x.NameMatches, x.VerifiedAt, x.Recipient is null || banks.IsUsableRecipient(x.Recipient)));
        }).WithSummary("The payout account on file (never the full number)");

        g.MapPost("/bank/check", async (BankCheck req, ICurrentUser me, IBankAccounts banks, IUserDirectory users, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            // The bank answers "who owns this number?", so the questions are counted and limited per rider.
            var recent = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*)::int FROM delivery.rider_bank_check WHERE rider_id = @me AND at > now() - interval '1 hour'", new { me = me.Id }, cancellationToken: ct));
            if (recent >= ChecksPerHour) return Error.Conflict("too_many_checks", "You have checked several accounts in the last hour. Try again later or ask operations to help.").ToProblem();
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO delivery.rider_bank_check (rider_id) VALUES (@me)", new { me = me.Id }, cancellationToken: ct));
            try
            {
                var name = await banks.ResolveAccountNameAsync(req.BankCode, req.AccountNumber, ct);
                var profile = (await users.GetContactAsync(me.Id, ct))?.FullName;
                return Results.Ok(new BankCheckResult(name, NameMatch.Matches(profile, name)));
            }
            catch (BankAccountException ex) { return Error.Validation("account_not_found", ex.Message).ToProblem(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Unavailable(); }
        }).Validate<BankCheck>().WithSummary("Ask the bank whose account this is, so the rider can confirm it is theirs");

        g.MapPut("/bank", async (SaveBank req, ICurrentUser me, IBankAccounts banks, IUserDirectory users, IFieldEncryption crypto, IAuditLog audit,
            IDbConnectionFactory db, CancellationToken ct) =>
        {
            string accountName, recipient, bankName;
            try
            {
                // Ask again: what is saved is what the bank says, not what the app sent.
                accountName = await banks.ResolveAccountNameAsync(req.BankCode, req.AccountNumber, ct);
                if (!string.Equals(Normalise(accountName), Normalise(req.AccountName), StringComparison.Ordinal))
                    return Error.Conflict("name_changed", "The bank now shows a different account name. Check the account again.").ToProblem();
                bankName = (await banks.ListBanksAsync(ct)).FirstOrDefault(b => b.Code == req.BankCode)?.Name ?? "Bank " + req.BankCode;
                recipient = await banks.CreateRecipientAsync(accountName, req.BankCode, req.AccountNumber, ct);
            }
            catch (BankAccountException ex) { return Error.Validation("account_not_accepted", ex.Message).ToProblem(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Unavailable(); }

            var matches = NameMatch.Matches((await users.GetContactAsync(me.Id, ct))?.FullName, accountName);
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO delivery.rider_bank (rider_id, bank_code, bank_name, account_enc, account_last4, account_name, name_matches)
                VALUES (@me, @BankCode, @bankName, @encrypted, @last4, @accountName, @matches)
                ON CONFLICT (rider_id) DO UPDATE SET bank_code = EXCLUDED.bank_code, bank_name = EXCLUDED.bank_name, account_enc = EXCLUDED.account_enc,
                    account_last4 = EXCLUDED.account_last4, account_name = EXCLUDED.account_name, name_matches = EXCLUDED.name_matches,
                    name_accepted_by = NULL, name_accepted_at = NULL,
                    verified_at = now(), updated_at = now()
                """, new { me = me.Id, req.BankCode, bankName, encrypted = crypto.Encrypt(req.AccountNumber), last4 = req.AccountNumber[^4..], accountName, matches }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("UPDATE delivery.rider SET transfer_recipient = @recipient WHERE user_id = @me", new { recipient, me = me.Id }, tx, cancellationToken: ct));
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "rider.bank_saved", "rider", me.Id.ToString(), After: new { bankName, last4 = req.AccountNumber[^4..], accountName, matches }), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new RiderBankDto(bankName, req.AccountNumber[^4..], accountName, matches, DateTimeOffset.UtcNow));
        }).Validate<SaveBank>().WithSummary("Save the confirmed account for payouts");

        g.MapDelete("/bank", async (ICurrentUser me, IAuditLog audit, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*)::int FROM delivery.rider_payout WHERE rider_id = @me AND status IN ('processing', 'pending')", new { me = me.Id }, cancellationToken: ct));
            if (open > 0) return Error.Conflict("payout_in_progress", "A payout to this account is still being sent. Remove it once it has arrived.").ToProblem();
            await using var tx = await conn.BeginTransactionAsync(ct);
            var removed = await conn.ExecuteAsync(new CommandDefinition("DELETE FROM delivery.rider_bank WHERE rider_id = @me", new { me = me.Id }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("UPDATE delivery.rider SET transfer_recipient = NULL WHERE user_id = @me", new { me = me.Id }, tx, cancellationToken: ct));
            if (removed > 0) await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "rider.bank_removed", "rider", me.Id.ToString()), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Remove the payout account");

        // Operations clears an account whose name does not look like the rider's (a relative's account, a spelling difference), so payouts can go to it.
        api.MapPost("/admin/riders/{id:guid}/bank/accept-name", async (Guid id, ICurrentUser me, IAuditLog audit, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var name = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("""
                UPDATE delivery.rider_bank SET name_accepted_by = @me, name_accepted_at = now()
                WHERE rider_id = @id AND NOT name_matches AND name_accepted_at IS NULL RETURNING account_name
                """, new { id, me = me.Id }, tx, cancellationToken: ct));
            if (name is null) return Error.Conflict("nothing_to_accept", "This rider has no account waiting for its name to be accepted.").ToProblem();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "rider.bank_name_accepted", "rider", id.ToString(), After: new { accountName = name }), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithTags(Tags.Admin).RequireAuthorization(Policies.Admin).WithSummary("Accept the account name although it differs from the rider's");
    }

    private static IResult Unavailable() =>
        Error.Unavailable("bank_unavailable", "We could not reach the bank service just now. Please try again in a moment.").ToProblem();

    internal static string Normalise(string s) => string.Join(' ', s.ToUpperInvariant().Split([' ', '.', ',', '-', '\''], StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>A rider's saved bank account is part of their data export and goes with the account.</summary>
internal sealed class RiderBankPersonalData(IDbConnectionFactory db) : IPersonalData
{
    public string Area => "rider_bank";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync(new CommandDefinition(
            "SELECT bank_name, account_last4, account_name, verified_at FROM delivery.rider_bank WHERE rider_id = @userId", new { userId }, cancellationToken: ct));
    }

    public Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM delivery.rider_bank WHERE rider_id = @userId", new { userId }, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("UPDATE delivery.rider SET transfer_recipient = NULL WHERE user_id = @userId", new { userId }, cancellationToken: ct));
    }
}
