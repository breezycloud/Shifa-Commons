using HealthMarket.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.FileProviders;

namespace HealthMarket.IntegrationTests;

/// <summary>The Production start-up guard: development-only settings must never reach production, and the message names each one.</summary>
public sealed class ProductionGuardsTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static (string, string?)[] Good => [("ConnectionStrings:Main", "Host=db;Database=x"), ("Payments:Gateway", "paystack"),
        ("Notifications:SmsProvider", "termii"), ("FileStore:Provider", "s3")];

    [Fact]
    public void Development_settings_are_allowed_outside_production()
    {
        ProductionGuards.Validate(new Env("Development"), Config(("Payments:Gateway", "fake"), ("Notifications:SmsProvider", "log")));
    }

    [Fact]
    public void A_properly_configured_production_starts()
    {
        ProductionGuards.Validate(new Env("Production"), Config(Good));
    }

    [Theory]
    [InlineData("Payments:Gateway", "fake", "Payments:Gateway")]
    [InlineData("Notifications:SmsProvider", "log", "Notifications:SmsProvider")]
    [InlineData("Identity:DevFixedCode", "123456", "Identity:DevFixedCode")]
    [InlineData("Deployment:DemoMode", "true", "Deployment:DemoMode")]
    [InlineData("Database:SampleData", "true", "Database:SampleData")]
    [InlineData("FileStore:Provider", "local", "FileStore:Provider")]
    [InlineData("ConnectionStrings:Main", "", "ConnectionStrings:Main")]
    public void Production_refuses_each_development_setting_and_names_it(string key, string value, string named)
    {
        var config = Config([.. Good.Where(g => g.Item1 != key), (key, value)]);
        var ex = Assert.Throws<InvalidOperationException>(() => ProductionGuards.Validate(new Env("Production"), config));
        Assert.Contains(named, ex.Message);
    }

    [Fact]
    public void Several_problems_are_all_listed_at_once()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ProductionGuards.Validate(new Env("Production"),
            Config(("Payments:Gateway", "fake"), ("Notifications:SmsProvider", "log"))));
        Assert.Contains("Payments:Gateway", ex.Message);
        Assert.Contains("Notifications:SmsProvider", ex.Message);
        Assert.Contains("ConnectionStrings:Main", ex.Message);
    }

    [Fact]
    public void A_single_node_may_keep_local_files_only_when_it_says_so()
    {
        ProductionGuards.Validate(new Env("Production"), Config([.. Good.Where(g => g.Item1 != "FileStore:Provider"),
            ("FileStore:Provider", "local"), ("FileStore:AllowLocalInProduction", "true")]));
    }

    [Fact]
    public void Commons_mode_allows_program_gateway_and_webhook_sms_without_commercial_secrets()
    {
        ProductionGuards.Validate(new Env("Production"), Config(
            ("ConnectionStrings:Main", "Host=db;Database=shifa"),
            ("Deployment:Mode", "commons"),
            ("Payments:Gateway", "program"),
            ("Notifications:SmsProvider", "webhook"),
            ("FileStore:Provider", "s3")));
    }

    [Fact]
    public void Production_refuses_program_gateway_in_marketplace_mode()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ProductionGuards.Validate(new Env("Production"), Config(
            ("ConnectionStrings:Main", "Host=db;Database=shifa"),
            ("Deployment:Mode", "marketplace"),
            ("Payments:Gateway", "program"),
            ("Notifications:SmsProvider", "termii"),
            ("FileStore:Provider", "s3"))));
        Assert.Contains("Payments:Gateway", ex.Message);
    }
}
