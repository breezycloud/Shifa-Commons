using System.Reflection;
using HealthMarket.BuildingBlocks.Modules;
using NetArchTest.Rules;

namespace HealthMarket.ArchitectureTests;

/// <summary>
/// Keeps the modular monolith splittable: modules talk through HealthMarket.Contracts only.
/// A failing test here means someone took a shortcut that would block extracting a module later.
/// </summary>
public class ModuleBoundaryTests
{
    private static readonly Assembly[] Modules = typeof(Program).Assembly.GetReferencedAssemblies()
        .Where(a => a.Name!.StartsWith("HealthMarket.Modules.", StringComparison.Ordinal))
        .Select(Assembly.Load)
        .ToArray();

    public static TheoryData<string> ModuleNames() => new(Modules.Select(m => m.GetName().Name!));

    [Fact]
    public void All_thirteen_modules_are_registered() => Assert.Equal(13, Modules.Length);

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void A_module_never_references_another_module(string module)
    {
        var assembly = Modules.Single(m => m.GetName().Name == module);
        var others = Modules.Where(m => m != assembly).Select(m => m.GetName().Name!).ToArray();

        var result = Types.InAssembly(assembly).ShouldNot().HaveDependencyOnAny(others).GetResult();

        Assert.True(result.IsSuccessful, $"{module} depends on another module: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Every_module_exposes_exactly_one_IModule(string module)
    {
        var assembly = Modules.Single(m => m.GetName().Name == module);
        Assert.Single(assembly.GetTypes(), t => typeof(IModule).IsAssignableFrom(t) && !t.IsAbstract);
    }

    [Fact]
    public void No_module_calls_a_payment_gateway_or_provider_outside_its_own_module()
    {
        var offenders = Modules.Where(m => m.GetName().Name != "HealthMarket.Modules.Payments")
            .SelectMany(m => Types.InAssembly(m).That().HaveNameMatching("Paystack|Flutterwave|ProgramGateway|FakeGateway").GetTypes()).ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void No_module_calls_an_ai_provider_outside_assistant()
    {
        var offenders = Modules.Where(m => m.GetName().Name != "HealthMarket.Modules.Assistant")
            .SelectMany(m => Types.InAssembly(m).That().HaveNameMatching("ClaudeAssistant|OpenAiCompatible|Anthropic").GetTypes()).ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Contracts_depend_on_nothing_in_the_solution()
    {
        var result = Types.InAssembly(typeof(HealthMarket.Contracts.IIntegrationEvent).Assembly)
            .ShouldNot().HaveDependencyOnAny("HealthMarket.BuildingBlocks", "HealthMarket.Modules", "Npgsql", "Dapper", "Microsoft.AspNetCore")
            .GetResult();
        Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Building_blocks_do_not_know_about_modules()
    {
        var result = Types.InAssembly(typeof(IModule).Assembly).ShouldNot().HaveDependencyOn("HealthMarket.Modules").GetResult();
        Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Integration_events_are_immutable_records()
    {
        var events = typeof(HealthMarket.Contracts.IIntegrationEvent).Assembly.GetTypes()
            .Where(t => typeof(HealthMarket.Contracts.IIntegrationEvent).IsAssignableFrom(t) && !t.IsInterface);
        Assert.All(events, e => Assert.All(e.GetProperties(), p => Assert.True(p.SetMethod is null || p.SetMethod.ReturnParameter
            .GetRequiredCustomModifiers().Any(m => m.Name == "IsExternalInit"), $"{e.Name}.{p.Name} must be init-only")));
    }
}
