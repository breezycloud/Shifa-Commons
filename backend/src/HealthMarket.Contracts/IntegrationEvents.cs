namespace HealthMarket.Contracts;

/// <summary>
/// Events published through the transactional outbox. Modules communicate with each other
/// only through these events and the interfaces in ModuleApis.cs; never by writing to
/// another module's tables. Delivery is at-least-once, so every handler must be idempotent.
/// </summary>
public interface IIntegrationEvent;

public sealed record OrderPlaced(Guid OrderId, Guid CustomerId, Guid PharmacyId, long TotalKobo) : IIntegrationEvent;

/// <summary>Any payable was paid. Orders additionally publish <see cref="OrderPaid"/>.</summary>
public sealed record PayablePaid(string Kind, Guid PayableId, Guid PaymentId, long AmountKobo) : IIntegrationEvent;

/// <summary>A paid consultation or lab booking was cancelled; refund <paramref name="RefundKobo"/> (0 = no refund).</summary>
public sealed record PayableCancelled(string Kind, Guid PayableId, long RefundKobo, string Reason) : IIntegrationEvent;

public sealed record OrderPaid(Guid OrderId, Guid PaymentId, long AmountKobo) : IIntegrationEvent;

public sealed record OrderStatusChanged(Guid OrderId, Guid CustomerId, Guid PharmacyId, string From, string To, bool WasPaid) : IIntegrationEvent;

/// <param name="DropoffLine">Street address and landmark the rider reads; null in events queued before they were added.</param>
public sealed record OrderReadyForPickup(
    Guid OrderId, Guid PharmacyId, Guid CustomerId, double DropoffLat, double DropoffLng,
    long DeliveryFeeKobo, string HandoverCode, bool ColdChain, string? DropoffLine = null, string? DropoffLandmark = null) : IIntegrationEvent;

public sealed record OrderRated(Guid OrderId, Guid PharmacyId, short Stars) : IIntegrationEvent;

public sealed record OrderPickedUp(Guid OrderId, Guid RiderId) : IIntegrationEvent;

public sealed record OrderDelivered(Guid OrderId, Guid RiderId) : IIntegrationEvent;

/// <param name="Reason">customer_unreachable | customer_refused | wrong_address | other.</param>
/// <summary>A delivery job opened (new, or sent again after a failed delivery). <paramref name="Riders"/> are the
/// riders who can take it now: online, near the pharmacy, with a cold box if needed, and not on another job.</summary>
public sealed record DeliveryJobOffered(Guid JobId, Guid OrderId, string PharmacyName, bool ColdChain, IReadOnlyList<RiderOffer> Riders) : IIntegrationEvent;

public sealed record RiderOffer(Guid RiderId, double PickupKm);

/// <summary>A rider earned <paramref name="AmountKobo"/> (kind: delivery | failed_trip). Payments mirrors it in the ledger, with <paramref name="EarningId"/> as the transaction id.</summary>
public sealed record RiderEarned(Guid EarningId, Guid RiderId, Guid JobId, string Kind, long AmountKobo) : IIntegrationEvent;

/// <summary>The provider confirmed a rider payout. Only this event posts the ledger and tells the rider.</summary>
public sealed record RiderPaidOut(Guid PayoutId, Guid RiderId, long AmountKobo, string Reference) : IIntegrationEvent;

/// <summary>A payout transfer was re-checked with the provider. <paramref name="Status"/> is paid, pending, or failed.</summary>
public sealed record RiderPayoutResolved(string Reference, string Status, long? AmountKobo, string? ProviderReference, string? Failure) : IIntegrationEvent;

/// <summary>The customer has not answered a failed delivery, and it will be cancelled at <paramref name="ReplyBy"/> if they still do not.</summary>
public sealed record FailedDeliveryCancelReminder(Guid OrderId, Guid CustomerId, DateTimeOffset ReplyBy) : IIntegrationEvent;

public sealed record DeliveryFailed(Guid OrderId, Guid RiderId, string Reason, string? Note) : IIntegrationEvent;

/// <summary>The pharmacy confirmed a failed delivery's package is back on its counter.</summary>
public sealed record DeliveryReturned(Guid OrderId, Guid PharmacyId) : IIntegrationEvent;

public sealed record PrescriptionFilled(Guid PrescriptionId, Guid OrderId) : IIntegrationEvent;

public sealed record PrescriptionReviewed(Guid PrescriptionId, Guid PatientId, string Status, string? Reason) : IIntegrationEvent;

public sealed record PharmacyApproved(Guid PharmacyId, Guid OwnerUserId) : IIntegrationEvent;

/// <summary>A reviewer decided on a pharmacy, lab or doctor application. <c>Decision</c> is approved, needs_changes or rejected; <c>Reason</c> is what the applicant is told.</summary>
public sealed record ApplicationReviewed(string OwnerKind, Guid OwnerId, Guid ApplicantUserId, string Name, string Decision, string? Reason) : IIntegrationEvent;

public sealed record RefillDue(Guid PlanId, Guid PatientId, DateOnly RunOn, bool PrescriptionValid, string? Problem) : IIntegrationEvent;

public sealed record ConsultConfirmed(Guid BookingId, Guid PatientId, Guid DoctorUserId, DateTimeOffset StartsAt, string Mode) : IIntegrationEvent;

public sealed record ConsultReminderDue(Guid BookingId, Guid PatientId, Guid DoctorUserId, DateTimeOffset StartsAt, string Mode) : IIntegrationEvent;

public sealed record ConsultCancelled(Guid BookingId, Guid PatientId, Guid DoctorUserId, DateTimeOffset StartsAt, string CancelledBy, long RefundKobo) : IIntegrationEvent;

public sealed record ConsultMessagePosted(Guid BookingId, long MessageId, Guid SenderUserId, Guid RecipientUserId) : IIntegrationEvent;

public sealed record LabBookingConfirmed(Guid BookingId, Guid PatientId, Guid LabId, DateTimeOffset WindowStart, string Mode) : IIntegrationEvent;

public sealed record LabResultsReady(Guid BookingId, Guid PatientId) : IIntegrationEvent;

public sealed record RefillCharged(Guid PlanId, Guid PatientId, Guid OrderId, long AmountKobo, DateOnly NextRunOn) : IIntegrationEvent;

/// <summary>A refill did not go ahead and needs the patient (prescription, price, card, stock).</summary>
public sealed record RefillHeld(Guid PlanId, Guid PatientId, string Reason, string Detail) : IIntegrationEvent;
