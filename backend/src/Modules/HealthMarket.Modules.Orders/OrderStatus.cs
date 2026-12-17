namespace HealthMarket.Modules.Orders;

/// <summary>Order lifecycle. The only source of truth for which transitions are legal.</summary>
public static class OrderStatus
{
    public const string PendingPayment = "pending_payment";
    public const string Placed = "placed";
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
    public const string Preparing = "preparing";
    public const string Ready = "ready";
    public const string OutForDelivery = "out_for_delivery";
    /// <summary>The rider could not hand it over and is taking it back to the pharmacy. The customer retries or cancels.</summary>
    public const string DeliveryFailed = "delivery_failed";
    public const string Delivered = "delivered";
    public const string Completed = "completed";
    public const string Cancelled = "cancelled";
    public const string Expired = "expired";
    public const string Disputed = "disputed";
    /// <summary>Delivered, disputed, and refunded by an admin. Goods were handed over, so stock is not restored.</summary>
    public const string Refunded = "refunded";

    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [PendingPayment] = [Placed, Cancelled, Expired],
        [Placed] = [Accepted, Rejected, Cancelled],
        [Accepted] = [Preparing, Ready],
        [Preparing] = [Ready],
        [Ready] = [OutForDelivery, Completed],          // Completed = collected at the counter (pickup orders)
        [OutForDelivery] = [Delivered, DeliveryFailed],
        [DeliveryFailed] = [Ready, Cancelled],         // Ready = send it again; Cancelled = full refund, back on the shelf
        [Delivered] = [Completed, Disputed],
        [Disputed] = [Completed, Refunded],
    };

    public static bool CanMove(string from, string to) => Allowed.TryGetValue(from, out var next) && next.Contains(to);

    /// <summary>Reserved stock goes back on the shelf when an order ends without being fulfilled.</summary>
    public static bool ReleasesStock(string to) => to is Cancelled or Rejected or Expired;

    public static bool IsTerminal(string status) => !Allowed.ContainsKey(status);
}
