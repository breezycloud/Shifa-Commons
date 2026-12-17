namespace HealthMarket.Api;

/// <summary>
/// Refuses to start Production with development-only settings. Missing secrets and malformed
/// provider settings are caught by each module's options validation (ValidateOnStart).
/// </summary>
internal static class ProductionGuards
{
    public static void Validate(IHostEnvironment env, IConfiguration config)
    {
        if (!env.IsProduction()) return;
        var problems = new List<string>();
        var mode = config["Deployment:Mode"] ?? "commons";
        if (string.IsNullOrWhiteSpace(config.GetConnectionString("Main"))) problems.Add("ConnectionStrings:Main is not set (set ConnectionStrings__Main to the PostgreSQL connection string).");
        if (config["Payments:Gateway"] == "fake") problems.Add("Payments:Gateway is 'fake'; use 'program' (commons mode), 'paystack' or 'flutterwave'.");
        if (config["Payments:Gateway"] == "program" && !string.Equals(mode, "commons", StringComparison.OrdinalIgnoreCase))
            problems.Add("Payments:Gateway is 'program', which requires Deployment:Mode to be 'commons'; use 'paystack' or 'flutterwave' in marketplace mode.");
        if (config["Notifications:SmsProvider"] == "log") problems.Add("Notifications:SmsProvider is 'log'; use 'webhook' or 'termii'.");
        if (!string.IsNullOrEmpty(config["Identity:DevFixedCode"])) problems.Add("Identity:DevFixedCode must not be set.");
        if (config.GetValue<bool>("Deployment:DemoMode")) problems.Add("Deployment:DemoMode must be false in Production.");
        if (config.GetValue<bool>("Database:SampleData")) problems.Add("Database:SampleData must be false (it loads sample fixtures).");
        if (config["FileStore:Provider"] == "local" && !config.GetValue<bool>("FileStore:AllowLocalInProduction"))
            problems.Add("FileStore:Provider is 'local'. Use 's3', or set FileStore:AllowLocalInProduction=true for a single node with a persistent encrypted volume.");
        if (problems.Count > 0)
            throw new InvalidOperationException("Refusing to start in Production:\n - " + string.Join("\n - ", problems));
    }
}
