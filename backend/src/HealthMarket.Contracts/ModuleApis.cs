using System.Data;

namespace HealthMarket.Contracts;

// Synchronous, in-process APIs one module offers to others. Implementations live in the
// owning module; callers depend only on these interfaces. If a module is later extracted to
// its own service, the implementation becomes an HTTP/gRPC client and callers do not change.

// ---- Identity ----
public sealed record UserContact(Guid UserId, string? PhoneE164, string? Email, string? FullName);

public interface IUserDirectory
{
    Task<UserContact?> GetContactAsync(Guid userId, CancellationToken ct);

    /// <summary>Finds the account for a phone, creating an empty one if needed (the person signs in later with OTP).</summary>
    Task<Guid> EnsureUserByPhoneAsync(string phoneE164, CancellationToken ct);
}

/// <summary>A person a patient books and orders for: a child, a parent, a partner.</summary>
public sealed record DependantRef(Guid Id, string FullName, string Relationship, DateOnly? DateOfBirth)
{
    /// <summary>What a doctor, lab or pharmacist reads next to the booking: "Chidi Okonkwo, child, 8 yrs".</summary>
    public string Label(DateOnly today)
    {
        var parts = new List<string> { FullName, Relationship.ToLowerInvariant() };
        if (DateOfBirth is { } dob && dob <= today)
        {
            var months = (today.Year - dob.Year) * 12 + today.Month - dob.Month - (today.Day < dob.Day ? 1 : 0);
            parts.Add(months < 24 ? $"{Math.Max(months, 0)} months" : $"{months / 12} yrs");   // dosing depends on age, and babies are counted in months
        }
        return string.Join(", ", parts);
    }
}

public interface IDependants
{
    /// <summary>The person, only if they belong to <paramref name="ownerId"/>; null otherwise, so one patient cannot book for another's dependant.</summary>
    Task<DependantRef?> FindAsync(Guid ownerId, Guid dependantId, CancellationToken ct);
}

/// <summary>Role grants are owned by Identity; other modules ask for them (e.g. approving a lab grants lab_staff).</summary>
public interface IRoleGrants
{
    Task GrantAsync(Guid userId, string role, string? partnerKind, Guid? partnerId, Guid? grantedBy, CancellationToken ct);
    Task RevokeAsync(Guid userId, string role, string? partnerKind, Guid? partnerId, CancellationToken ct);
    Task<IReadOnlyList<PartnerMember>> ListPartnerMembersAsync(string partnerKind, Guid partnerId, CancellationToken ct);
}

public sealed record PartnerMember(Guid UserId, string? PhoneE164, string? FullName, string Role, DateTimeOffset GrantedAt);

/// <summary>Health details a patient chose to share with the assistant (consent purpose ai_profile_context).</summary>
public sealed record HealthContext(string? Allergies, string? Conditions, string? Medications, string? BloodGroup, string? Genotype);

public interface IHealthContext
{
    /// <summary>Null unless the patient's latest ai_profile_context consent is a grant.</summary>
    Task<HealthContext?> GetForAssistantAsync(Guid userId, CancellationToken ct);
}

// ---- Privacy (NDPA 2023 data subject rights) ----
/// <summary>Each module that holds personal data exports and erases its own part.</summary>
public interface IPersonalData
{
    string Area { get; }
    Task<object?> ExportAsync(Guid userId, CancellationToken ct);
    /// <summary>A reason the account cannot be deleted yet (e.g. an order in progress), or null.</summary>
    Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct);
    /// <summary>Deletes or anonymises personal data. Records kept under a legal obligation stay, detached from identity.</summary>
    Task EraseAsync(Guid userId, CancellationToken ct);
}

// ---- Catalogue ----
public sealed record ProductSummary(Guid Id, string Name, bool RxRequired, bool ColdChain, bool IsActive);

public interface IProductCatalogue
{
    Task<IReadOnlyDictionary<Guid, ProductSummary>> GetAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct);
}

// ---- Pharmacy ----
public sealed record PharmacyInfo(Guid Id, string Name, string Status, string PhoneE164, double Lat, double Lng,
                                  short RegionId, string? GatewaySubaccount, string? AddressLine = null);

public interface IPharmacyDirectory
{
    Task<PharmacyInfo?> GetAsync(Guid pharmacyId, CancellationToken ct);
}

public sealed record StockLine(Guid ProductId, int Qty);
public sealed record ReservedLine(Guid ProductId, int Qty, long UnitPriceKobo);

/// <summary>
/// Stock changes that must commit atomically with the caller's own writes, so they run on the
/// caller's connection and transaction (same database, different schema).
/// </summary>
public interface IStockReservations
{
    /// <summary>Decrements stock for every line, or returns null if any line is short or the pharmacy is not active. On null the caller must roll back.</summary>
    Task<IReadOnlyList<ReservedLine>?> ReserveAsync(IDbConnection conn, IDbTransaction tx, Guid pharmacyId,
                                                     IReadOnlyList<StockLine> lines, CancellationToken ct);

    Task ReleaseAsync(IDbConnection conn, IDbTransaction tx, Guid pharmacyId, IReadOnlyList<StockLine> lines, CancellationToken ct);
}

// ---- Prescriptions ----
public sealed record PrescriptionCheck(bool IsValid, string? Problem, int FillsRemaining);

public interface IPrescriptionValidity
{
    /// <summary>Approved, not expired, owned by the patient, and with fills left.</summary>
    Task<PrescriptionCheck> CheckAsync(Guid prescriptionId, Guid patientId, CancellationToken ct);
}

public sealed record EPrescriptionItem(Guid? ProductId, string WrittenName, string? Dosage, int? Quantity);
public sealed record EPrescription(Guid PatientId, Guid ConsultId, Guid DoctorId, Guid DoctorUserId, string DoctorName, string MdcnFolio,
                                   string? Facility, IReadOnlyList<EPrescriptionItem> Items, DateOnly ValidUntil, short RefillsAllowed, Guid? PharmacyId);

/// <summary>Doctors issue prescriptions during a consult; they are approved at issue (the prescriber is verified).</summary>
public interface IEPrescribing
{
    Task<Guid> IssueAsync(EPrescription prescription, CancellationToken ct);
}

// ---- Delivery ----
public sealed record DeliveryQuote(long FeeKobo, int EtaMinutes, double DistanceKm);

public interface IDeliveryQuotes
{
    /// <summary>Null when the address is outside the pharmacy's delivery range.</summary>
    Task<DeliveryQuote?> QuoteAsync(Guid pharmacyId, double lat, double lng, CancellationToken ct);
}

// ---- Orders ----
public sealed record OrderPaymentInfo(Guid OrderId, Guid CustomerId, Guid PharmacyId, string Status,
                                      long SubtotalKobo, long DeliveryKobo, long ServiceFeeKobo, long TotalKobo);

public interface IOrderPayments
{
    Task<OrderPaymentInfo?> GetAsync(Guid orderId, CancellationToken ct);
}

public sealed record PlacementAddress(string Line1, string? Landmark, double Lat, double Lng);

/// <param name="OrderId">Chosen by the caller so a retried placement returns the same order instead of a second one.</param>
/// <param name="MaxSubtotalKobo">Refuse (nothing committed) if current prices exceed this.</param>
public sealed record OrderPlacementRequest(Guid OrderId, Guid CustomerId, Guid PharmacyId, IReadOnlyList<StockLine> Lines,
                                           PlacementAddress DeliveryAddress, Guid? PrescriptionId, long? MaxSubtotalKobo, TimeSpan PaymentWindow);

public sealed record OrderPlacementResult(Guid? OrderId, long SubtotalKobo, long TotalKobo, string? ErrorCode, string? ErrorMessage)
{
    public bool Succeeded => OrderId is not null;
}

/// <summary>Order creation for system callers (the refill engine). Same rules as the customer endpoint.</summary>
public interface IOrderPlacement
{
    Task<OrderPlacementResult> PlaceAsync(OrderPlacementRequest request, CancellationToken ct);
    /// <summary>Cancels an order that was never paid and releases its stock. No-op otherwise.</summary>
    Task CancelUnpaidAsync(Guid orderId, string reason, CancellationToken ct);
}

// ---- Payments ----
public static class PayableKinds
{
    public const string Order = "order";
    public const string Consult = "consult";
    public const string Lab = "lab";
}

/// <summary>Something a customer pays for. Amounts are kobo and come from the owning module, never the client.</summary>
public sealed record PayableInfo(string Kind, Guid Id, Guid CustomerId, string VendorKind, Guid VendorId, string? VendorSubaccount,
                                 string Status, bool AwaitingPayment, long SubtotalKobo, long DeliveryKobo, long ServiceFeeKobo, long TotalKobo);

/// <summary>Implemented by each module that sells something (orders, consultations, lab bookings).</summary>
public interface IPayableSource
{
    string Kind { get; }
    Task<PayableInfo?> GetAsync(Guid id, CancellationToken ct);
}

public enum RecurringChargeOutcome { Succeeded, Pending, Failed, MethodUnavailable }

public sealed record RecurringChargeResult(RecurringChargeOutcome Outcome, string? Problem);

/// <summary>Charges a saved card or bank mandate without the customer present.</summary>
public interface IRecurringCharges
{
    Task<bool> CanChargeAsync(Guid paymentAuthorizationId, Guid userId, CancellationToken ct);

    /// <summary>
    /// Idempotent per order: an earlier successful charge is reported, an unknown outcome is
    /// re-verified with the gateway, and only then is a new attempt made.
    /// </summary>
    Task<RecurringChargeResult> ChargeOrderAsync(Guid orderId, Guid paymentAuthorizationId, CancellationToken ct);
}

// ---- Notifications ----
public interface ISmsSender
{
    Task SendAsync(string phoneE164, string message, CancellationToken ct);
}

/// <summary>
/// The short order reference people read out and type ("#9EC089"): the last 6 hex digits of the id, which are
/// random in a UUIDv7. The first digits encode the creation time, so they repeat across orders placed together.
/// Apps, texts and the support console all use this one form.
/// </summary>
public static class OrderReference
{
    public static string Of(Guid id) => "#" + id.ToString("N")[^6..].ToUpperInvariant();
}

// ---- Rider payouts (Payments moves the money; Delivery owns the payout row) ----

/// <summary>What the payment provider says about one rider transfer. <paramref name="Status"/> is paid, pending, or failed.</summary>
public sealed record PayoutTransferResult(string Status, long? AmountKobo, string? ProviderReference, string? Failure);

/// <summary>
/// Sends a rider payout through the payment provider. The payout row in Delivery stays the source of truth:
/// this only talks to the provider, and it never reports paid unless the provider says the transfer succeeded.
/// </summary>
public interface IRiderPayoutTransfers
{
    /// <summary>The transfer for this reference, or null when the provider has none. Does not create one.</summary>
    Task<PayoutTransferResult?> FindAsync(string reference, CancellationToken ct);

    /// <summary>
    /// Sends the transfer, or returns the one this reference already created.
    /// Throws when the provider cannot be reached, so the caller leaves the payout in progress and retries.
    /// A definite rejection (unknown recipient, insufficient balance) comes back as <c>failed</c>.
    /// </summary>
    Task<PayoutTransferResult> SendOrVerifyAsync(string reference, long amountKobo, string recipientCode, CancellationToken ct);
}

// ---- Bank accounts (rider payouts) ----
public sealed record Bank(string Code, string Name);

/// <summary>A bank account that cannot be used: unknown number, wrong bank, or the provider refused it.</summary>
public sealed class BankAccountException(string message) : Exception(message);

/// <summary>The provider cannot set payout accounts up for this business right now (for example the account is not enabled for subaccounts yet). Nothing is wrong with the details.</summary>
public sealed class PayoutSetupUnavailableException(string message) : Exception(message);

/// <summary>Asks the payment provider who owns an account and sets it up as a payout recipient. Delivery uses it; Payments implements it.</summary>
public interface IBankAccounts
{
    Task<IReadOnlyList<Bank>> ListBanksAsync(CancellationToken ct);

    /// <summary>The name the bank holds the account under. Throws <see cref="BankAccountException"/> when it cannot be resolved.</summary>
    Task<string> ResolveAccountNameAsync(string bankCode, string accountNumber, CancellationToken ct);

    /// <summary>Registers the account for payouts and returns the provider's recipient code (RCP_…).</summary>
    Task<string> CreateRecipientAsync(string accountName, string bankCode, string accountNumber, CancellationToken ct);

    /// <summary>Whether a saved payout recipient code can be paid through the payment provider that is on now (codes belong to the provider that made them).</summary>
    bool IsUsableRecipient(string recipientCode);

    /// <summary>
    /// Sets up (or, with <paramref name="existingCode"/>, changes) the provider's split subaccount a vendor is paid through, from the bank account
    /// they entered. The platform's commission percentage for that kind of vendor is passed to the provider as its default share.
    /// </summary>
    Task<PayoutSubaccount> SaveSubaccountAsync(string vendorKind, string? existingCode, string businessName, string bankCode, string accountNumber,
        string? contactName, string? contactPhone, CancellationToken ct);

    /// <summary>Stops the provider settling to this subaccount; payments then settle to the platform account until another is set.</summary>
    Task DeactivateSubaccountAsync(string subaccountCode, CancellationToken ct);
}

/// <param name="Code">The provider's subaccount code (ACCT_…).</param>
/// <param name="AccountName">The name the bank holds the account under, as the provider reports it.</param>
public sealed record PayoutSubaccount(string Code, string AccountName);
