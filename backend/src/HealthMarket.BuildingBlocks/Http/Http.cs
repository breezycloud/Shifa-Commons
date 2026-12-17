namespace HealthMarket.BuildingBlocks.Http;

public static class RateLimitPolicies
{
    /// <summary>OTP send/verify: strict, per client IP.</summary>
    public const string Otp = "otp";
    /// <summary>Search and other anonymous reads.</summary>
    public const string Search = "search";
    /// <summary>Everything authenticated, per user.</summary>
    public const string User = "user";
}

public static class Tags
{
    public const string Auth = "Auth";
    public const string Me = "Me";
    public const string Catalogue = "Catalogue";
    public const string Pharmacies = "Pharmacies";
    public const string Orders = "Orders";
    public const string Payments = "Payments";
    public const string Prescriptions = "Prescriptions";
    public const string Delivery = "Delivery";
    public const string Refills = "Refills";
    public const string Assistant = "Assistant";
    public const string Consultations = "Consultations";
    public const string Labs = "Labs";
    public const string Partner = "Partner portal";
    public const string Admin = "Admin";
}

public static class Geo
{
    /// <summary>Great-circle distance in kilometres.</summary>
    public static double HaversineKm(double lat1, double lng1, double lat2, double lng2)
    {
        const double r = 6371.0088;
        static double Rad(double d) => d * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLng = Rad(lng2 - lng1);
        var a = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(dLng / 2), 2);
        return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}

/// <summary>
/// Normalises every incoming DateTimeOffset to UTC. Phones in the deployment region may send local offsets or no
/// offset at all; PostgreSQL timestamptz via Npgsql accepts only offset 0. Output is always UTC.
/// </summary>
public sealed class UtcDateTimeOffsetConverter(string? timeZoneId = null) : System.Text.Json.Serialization.JsonConverter<DateTimeOffset>
{
    private readonly TimeZoneInfo _local = Resolve(timeZoneId);

    private static TimeZoneInfo Resolve(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) id = "Africa/Lagos";
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    public override DateTimeOffset Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
    {
        var raw = reader.GetString() ?? throw new System.Text.Json.JsonException("Expected a date-time string.");
        // A timestamp without an offset is read as the deployment's local time, not server UTC.
        if (DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var dt)
            && dt.Kind == DateTimeKind.Unspecified)
            return new DateTimeOffset(dt, _local.GetUtcOffset(dt)).ToUniversalTime();
        return DateTimeOffset.Parse(raw, System.Globalization.CultureInfo.InvariantCulture).ToUniversalTime();
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, DateTimeOffset value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToUniversalTime());
}
