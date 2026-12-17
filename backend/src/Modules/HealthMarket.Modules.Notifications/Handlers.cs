using System.Globalization;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Notifications;

/// <summary>What each event tells whom. Texts are short (SMS-length) and say what to do next.</summary>
internal sealed class Handlers(Notifier notify, IOrderPayments orders, IPharmacyDirectory pharmacies, IRoleGrants grants,
    Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment) :
    IIntegrationEventHandler<OrderStatusChanged>, IIntegrationEventHandler<OrderPaid>, IIntegrationEventHandler<PrescriptionReviewed>,
    IIntegrationEventHandler<RefillDue>, IIntegrationEventHandler<RefillCharged>, IIntegrationEventHandler<RefillHeld>,
    IIntegrationEventHandler<ConsultConfirmed>, IIntegrationEventHandler<ConsultReminderDue>, IIntegrationEventHandler<ConsultCancelled>,
    IIntegrationEventHandler<ConsultMessagePosted>, IIntegrationEventHandler<LabBookingConfirmed>, IIntegrationEventHandler<LabResultsReady>,
    IIntegrationEventHandler<DeliveryJobOffered>, IIntegrationEventHandler<RiderPaidOut>,
    IIntegrationEventHandler<FailedDeliveryCancelReminder>, IIntegrationEventHandler<ApplicationReviewed>
{
    private readonly TimeZoneInfo _tz = deployment.Value.ResolveTimeZone();

    private string Local(DateTimeOffset t) =>
        TimeZoneInfo.ConvertTime(t, _tz).ToString("ddd d MMM, h:mm tt", CultureInfo.InvariantCulture);

    private static string Short(Guid id) => OrderReference.Of(id);

    private static Dictionary<string, string> Data(string type, Guid id) => new() { ["type"] = type, ["id"] = id.ToString() };

    /// Partner messages also name the pharmacy, so the app opens that pharmacy's board.
    private static Dictionary<string, string> PartnerOrder(Guid orderId, Guid pharmacyId) =>
        new(Data("partner_order", orderId)) { ["pharmacyId"] = pharmacyId.ToString() };

    public Task HandleAsync(OrderStatusChanged e, CancellationToken ct)
    {
        var (text, critical) = e.To switch
        {
            "accepted" => ("Your order was accepted and is being prepared.", false),
            "rejected" => ("The pharmacy could not fulfil your order. A full refund is on its way.", true),
            "ready" => ("Your order is ready.", false),
            "out_for_delivery" => ("Your order is on the way. Have your delivery code ready.", false),
            "delivery_failed" => ("We could not deliver your order. Open the app to send it again or cancel for a full refund.", true),
            "cancelled" when e.WasPaid => ("Your order was cancelled. A full refund is on its way.", true),
            "delivered" => ("Your order was delivered. Tap to confirm or report a problem.", false),
            "expired" => ("Your unpaid order expired and the items were released.", false),
            "refunded" => ("Your dispute was resolved with a full refund.", true),
            _ => (null, false)
        };
        var toCustomer = text is null ? Task.CompletedTask
            : notify.SendAsync(e.CustomerId, "Order update", $"Order {Short(e.OrderId)}: {text}", Data("order", e.OrderId), critical, ct);
        return e.To == "delivery_failed" ? Task.WhenAll(toCustomer, TellPharmacyAsync(e, ct)) : toCustomer;
    }

    public Task HandleAsync(FailedDeliveryCancelReminder e, CancellationToken ct) =>
        notify.SendAsync(e.CustomerId, "Order update",
            $"Order {Short(e.OrderId)}: we still have not heard back. We will cancel it and refund you in full at {Local(e.ReplyBy)} unless you send it again or cancel it yourself.",
            Data("order", e.OrderId), critical: true, ct);

    /// <summary>The package is coming back; the shelf (or a new rider) needs it.</summary>
    private async Task TellPharmacyAsync(OrderStatusChanged e, CancellationToken ct)
    {
        if (await pharmacies.GetAsync(e.PharmacyId, ct) is not { } pharmacy) return;
        var text = $"Order {Short(e.OrderId)} could not be delivered. The rider is bringing it back to you.";
        foreach (var member in (await grants.ListPartnerMembersAsync("pharmacy", pharmacy.Id, ct)).DistinctBy(m => m.UserId))   // one message per person, not per role
            await notify.SendAsync(member.UserId, "Delivery failed", text, PartnerOrder(e.OrderId, pharmacy.Id), critical: false, ct);
    }

    public async Task HandleAsync(OrderPaid e, CancellationToken ct)
    {
        var order = await orders.GetAsync(e.OrderId, ct);
        if (order is null || await pharmacies.GetAsync(order.PharmacyId, ct) is not { } pharmacy) return;
        var text = $"New paid order {Short(e.OrderId)}. Accept it in the partner app within 5 minutes.";
        foreach (var member in (await grants.ListPartnerMembersAsync("pharmacy", pharmacy.Id, ct)).DistinctBy(m => m.UserId))   // one message per person, not per role
            await notify.SendAsync(member.UserId, "New order", text, PartnerOrder(e.OrderId, pharmacy.Id), critical: false, ct);
        await notify.SendToPhoneAsync(pharmacy.PhoneE164, text, ct);
    }

    public Task HandleAsync(PrescriptionReviewed e, CancellationToken ct)
    {
        var text = e.Status switch
        {
            "approved" => "Your prescription is approved. You can now order your medicine.",
            "needs_clarification" => $"The pharmacist needs more detail on your prescription: {e.Reason}",
            "rejected" => $"Your prescription could not be accepted: {e.Reason}",
            _ => null
        };
        return text is null ? Task.CompletedTask : notify.SendAsync(e.PatientId, "Prescription", text, Data("prescription", e.PrescriptionId), critical: true, ct);
    }

    public Task HandleAsync(RefillDue e, CancellationToken ct) =>
        notify.SendAsync(e.PatientId, "Refill coming up", e.PrescriptionValid
            ? $"Your refill is scheduled for {e.RunOn.ToString("ddd d MMM", CultureInfo.InvariantCulture)}. Open the app to skip or change it."
            : $"Your refill on {e.RunOn.ToString("ddd d MMM", CultureInfo.InvariantCulture)} is on hold: {e.Problem}",
            Data("refill_plan", e.PlanId), critical: !e.PrescriptionValid, ct);

    public Task HandleAsync(RefillCharged e, CancellationToken ct) =>
        notify.SendAsync(e.PatientId, "Refill paid",
            $"Your refill is paid ({Naira.Format(e.AmountKobo)} + delivery). Next refill: {e.NextRunOn.ToString("ddd d MMM", CultureInfo.InvariantCulture)}.",
            Data("order", e.OrderId), critical: true, ct);

    public Task HandleAsync(RefillHeld e, CancellationToken ct) =>
        notify.SendAsync(e.PatientId, "Refill on hold", $"Your refill is on hold. {e.Detail} Open the app to continue.", Data("refill_plan", e.PlanId), critical: true, ct);

    public async Task HandleAsync(ConsultConfirmed e, CancellationToken ct)
    {
        await notify.SendAsync(e.PatientId, "Consult booked", $"Your {Mode(e.Mode)} consult is confirmed for {Local(e.StartsAt)}.", Data("consult", e.BookingId), critical: true, ct);
        await notify.SendAsync(e.DoctorUserId, "New booking", $"New {Mode(e.Mode)} consult on {Local(e.StartsAt)}.", Data("partner_consult", e.BookingId), critical: false, ct);
    }

    public async Task HandleAsync(ConsultReminderDue e, CancellationToken ct)
    {
        await notify.SendAsync(e.PatientId, "Consult soon", $"Your {Mode(e.Mode)} consult starts at {Local(e.StartsAt)}. Open the app to join.", Data("consult", e.BookingId), critical: true, ct);
        await notify.SendAsync(e.DoctorUserId, "Consult soon", $"Your next consult starts at {Local(e.StartsAt)}.", Data("partner_consult", e.BookingId), critical: false, ct);
    }

    public async Task HandleAsync(ConsultCancelled e, CancellationToken ct)
    {
        var refund = e.RefundKobo > 0 ? $" A refund of {Naira.Format(e.RefundKobo)} is on its way." : "";
        if (e.CancelledBy == "doctor")
            await notify.SendAsync(e.PatientId, "Consult cancelled", $"Your doctor cancelled the consult on {Local(e.StartsAt)}.{refund} Book another time in the app.", Data("consult", e.BookingId), critical: true, ct);
        else
        {
            await notify.SendAsync(e.PatientId, "Consult cancelled", $"Your consult on {Local(e.StartsAt)} is cancelled.{refund}", Data("consult", e.BookingId), critical: true, ct);
            await notify.SendAsync(e.DoctorUserId, "Consult cancelled", $"The patient cancelled the consult on {Local(e.StartsAt)}.", Data("partner_consult", e.BookingId), critical: false, ct);
        }
    }

    // Chat: push only. Message text is never put in a notification (it can be read on a locked screen).
    public Task HandleAsync(ConsultMessagePosted e, CancellationToken ct) =>
        notify.SendAsync(e.RecipientUserId, "New message", "You have a new consult message.", Data("consult_chat", e.BookingId), critical: false, ct);

    public Task HandleAsync(LabBookingConfirmed e, CancellationToken ct) =>
        notify.SendAsync(e.PatientId, "Lab test booked",
            e.Mode == "home" ? $"Your home sample collection is booked for {Local(e.WindowStart)}." : $"Your lab visit is booked for {Local(e.WindowStart)}.",
            Data("lab_booking", e.BookingId), critical: true, ct);

    public Task HandleAsync(LabResultsReady e, CancellationToken ct) =>
        notify.SendAsync(e.PatientId, "Results ready", "Your lab results are ready. Open the app to view them securely.", Data("lab_booking", e.BookingId), critical: true, ct);

    // Push only: by the time a text arrives another rider has usually taken the job, and texting every
    // nearby rider for every order costs more than it brings.
    public async Task HandleAsync(DeliveryJobOffered e, CancellationToken ct)
    {
        var cold = e.ColdChain ? " Needs a cold box." : "";
        foreach (var r in e.Riders)
            await notify.PushOnlyAsync(r.RiderId, "New delivery nearby",
                string.Create(CultureInfo.InvariantCulture, $"Pickup at {e.PharmacyName}, {r.PickupKm:0.#} km from you.{cold} Open the app to accept."),
                Data("rider_job", e.JobId), ct);
    }

    // Money moved: push with an SMS as well, so a rider without the app still hears about it.
    public Task HandleAsync(RiderPaidOut e, CancellationToken ct) =>
        notify.SendAsync(e.RiderId, "You were paid", $"You were paid {Naira.Format(e.AmountKobo)} for your deliveries. Reference: {e.Reference}.",
            Data("rider_earnings", e.PayoutId), critical: true, ct);

    // The applicant is told by text as well as push, so a decision is never missed by someone who has not opened the app.
    public Task HandleAsync(ApplicationReviewed e, CancellationToken ct)
    {
        var what = e.OwnerKind switch { "pharmacy" => "pharmacy", "lab" => "laboratory", _ => "doctor profile" };
        var text = e.Decision switch
        {
            "approved" => $"Good news: your {what} \"{e.Name}\" is approved. Sign in to the app to get started.",
            "needs_changes" => $"Your {what} \"{e.Name}\" needs a change before we can approve it: {e.Reason} Open the app to fix it and send it back.",
            "rejected" => $"We could not approve your {what} \"{e.Name}\": {e.Reason} If you think this is a mistake, contact support.",
            _ => null
        };
        return text is null ? Task.CompletedTask : notify.SendAsync(e.ApplicantUserId, "Your application", text, Data($"{e.OwnerKind}_application", e.OwnerId), critical: true, ct);
    }

    private static string Mode(string mode) => mode switch { "video" => "video", "chat" => "chat", _ => "in-person" };
}

internal static class Naira
{
    /// <summary>₦12,400 or ₦12,400.50; amounts are kobo.</summary>
    public static string Format(long kobo) =>
        kobo % 100 == 0
            ? string.Create(CultureInfo.InvariantCulture, $"₦{kobo / 100:N0}")
            : string.Create(CultureInfo.InvariantCulture, $"₦{kobo / 100m:N2}");
}
