namespace HealthMarket.BuildingBlocks;

/// <summary>
/// Deployment profile and regional configuration so city, timezone, currency, phone format,
/// emergency numbers, and zero-commission NGO/public-health mode are configuration, not code.
/// </summary>
public sealed class DeploymentOptions
{
    public const string Section = "Deployment";

    /// <summary>"commons" (zero-commission NGO / DPI mode) or "marketplace".</summary>
    public string Mode { get; set; } = "commons";

    public string Name { get; set; } = "Shifa Commons";
    public string RegionName { get; set; } = "Abuja, FCT";
    public string TimeZone { get; set; } = "Africa/Lagos";
    public string CurrencyCode { get; set; } = "NGN";
    public string CurrencySymbol { get; set; } = "₦";
    public string CurrencyLocale { get; set; } = "en_NG";
    public string[] DefaultEmergencyNumbers { get; set; } = ["112"];

    /// <summary>False restricts phone numbers to +234 Nigerian mobile format; true accepts any valid E.164 number.</summary>
    public bool AllowInternationalPhones { get; set; }

    /// <summary>Commons mode charges 0 vendor commission by default unless explicitly opted in.</summary>
    public bool ChargeVendorCommissionInCommons { get; set; }

    /// <summary>Enables demo-account quick-login metadata in public config. Always refused in Production.</summary>
    public bool DemoMode { get; set; }

    public string SupportContact { get; set; } = "";
    public string PrivacyNoticeUrl { get; set; } = "";

    public bool IsCommons => string.Equals(Mode, "commons", StringComparison.OrdinalIgnoreCase);

    public TimeZoneInfo ResolveTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(TimeZone); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }
}
