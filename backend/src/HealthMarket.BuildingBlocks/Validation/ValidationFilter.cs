using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.BuildingBlocks.Validation;

/// <summary>Runs the registered <see cref="IValidator{T}"/> for the first argument of type T.</summary>
public sealed class ValidationFilter<T> : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var validator = ctx.HttpContext.RequestServices.GetService<IValidator<T>>();
        var arg = ctx.Arguments.OfType<T>().FirstOrDefault();
        if (validator is null || arg is null) return await next(ctx);

        var result = await validator.ValidateAsync(arg, ctx.HttpContext.RequestAborted);
        if (result.IsValid) return await next(ctx);

        return TypedResults.ValidationProblem(result.ToDictionary());
    }
}

public static class ValidationExtensions
{
    public static RouteHandlerBuilder Validate<T>(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter<ValidationFilter<T>>().ProducesValidationProblem();
}

public static class CommonRules
{
    /// <summary>Nigerian mobile number in E.164 form, e.g. +2348031234567.</summary>
    public static IRuleBuilderOptions<T, string> NigerianMobile<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().Matches(@"^\+234[789][01]\d{8}$").WithMessage("Use a Nigerian mobile number like +2348031234567.");

    /// <summary>Either strict Nigerian mobile format or any E.164 mobile number when AllowInternationalPhones is enabled.</summary>
    public static IRuleBuilderOptions<T, string> MobilePhone<T>(this IRuleBuilder<T, string> rule, bool allowInternational) =>
        allowInternational
            ? rule.NotEmpty().Matches(@"^\+[1-9]\d{7,14}$").WithMessage("Use an international mobile number in E.164 format, e.g. +2348031234567.")
            : rule.NigerianMobile();

    /// <summary>Coordinates on Earth. Service-area checks happen against geo.region, not here.</summary>
    public static IRuleBuilderOptions<T, double> Latitude<T>(this IRuleBuilder<T, double> rule) =>
        rule.InclusiveBetween(-90, 90);

    public static IRuleBuilderOptions<T, double> Longitude<T>(this IRuleBuilder<T, double> rule) =>
        rule.InclusiveBetween(-180, 180);
}
