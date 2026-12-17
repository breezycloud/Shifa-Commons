using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HealthMarket.BuildingBlocks.Auth;

public static class Roles
{
    public const string Customer = "customer";
    public const string PharmacyOwner = "pharmacy_owner";
    public const string Pharmacist = "pharmacist";
    public const string PharmacyStaff = "pharmacy_staff";
    public const string Doctor = "doctor";
    public const string LabStaff = "lab_staff";
    public const string Rider = "rider";
    public const string Admin = "admin";
    public const string Finance = "finance";
    public const string ClinicalReviewer = "clinical_reviewer";
}

public static class Policies
{
    public const string Customer = nameof(Customer);
    public const string PharmacyStaff = nameof(PharmacyStaff);
    /// <summary>Licensed pharmacist (or superintendent owner): may approve prescriptions.</summary>
    public const string Pharmacist = nameof(Pharmacist);
    public const string Rider = nameof(Rider);
    public const string Admin = nameof(Admin);
    public const string Finance = nameof(Finance);
    public const string Doctor = nameof(Doctor);
    public const string LabStaff = nameof(LabStaff);
    public const string ClinicalReviewer = nameof(ClinicalReviewer);
}

public static class PartnerKinds
{
    public const string Pharmacy = "pharmacy";
    public const string Lab = "lab";
    public const string Doctor = "doctor";
}

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "healthmarket";
    public string Audience { get; set; } = "healthmarket-clients";
    /// <summary>Base64, at least 32 bytes. Comes from a secret store, never appsettings in production.</summary>
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;

    public SymmetricSecurityKey Key() => new(Convert.FromBase64String(SigningKey));
}

/// <summary>A role grant, optionally scoped to a partner (e.g. pharmacist at pharmacy X).</summary>
public sealed record RoleGrant(string Role, string? PartnerKind = null, Guid? PartnerId = null);

public interface ITokenService
{
    (string Token, DateTimeOffset ExpiresAt) CreateAccessToken(Guid userId, IReadOnlyCollection<RoleGrant> grants);
}

internal sealed class TokenService(IOptions<JwtOptions> options, TimeProvider clock) : ITokenService
{
    public (string Token, DateTimeOffset ExpiresAt) CreateAccessToken(Guid userId, IReadOnlyCollection<RoleGrant> grants)
    {
        var o = options.Value;
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(o.AccessTokenMinutes);

        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, userId.ToString()) };
        foreach (var g in grants)
        {
            claims.Add(new Claim(CurrentUser.RoleClaim, g.Role));
            // kind:id:role, so "owner of pharmacy A" never implies "owner of pharmacy B".
            if (g.PartnerKind is not null && g.PartnerId is not null)
                claims.Add(new Claim(CurrentUser.PartnerClaim, $"{g.PartnerKind}:{g.PartnerId}:{g.Role}"));
        }

        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = o.Issuer,
            Audience = o.Audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = now.UtcDateTime,
            IssuedAt = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(o.Key(), SecurityAlgorithms.HmacSha256)
        });
        return (token, expires);
    }
}

public interface ICurrentUser
{
    Guid Id { get; }
    bool IsInRole(string role);
    /// <summary>Partner ids of the given kind this user acts for (a pharmacist may serve one pharmacy).</summary>
    IReadOnlyList<Guid> PartnerIds(string kind);
    bool ActsFor(string kind, Guid partnerId);
    /// <summary>Holds this specific role at this specific partner (e.g. pharmacy_owner at pharmacy X).</summary>
    bool HasPartnerRole(string kind, Guid partnerId, params string[] roles);
}

/// <summary>ICurrentUser over any principal (HTTP request, SignalR connection).</summary>
public sealed class PrincipalUser(ClaimsPrincipal principal) : ICurrentUser
{
    public Guid Id => Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id)
        ? id
        : throw new UnauthorizedAccessException("Not signed in.");

    public bool IsInRole(string role) => principal.HasClaim(CurrentUser.RoleClaim, role);

    private IEnumerable<(string Kind, Guid Id, string Role)> Partners() =>
        principal.FindAll(CurrentUser.PartnerClaim)
            .Select(c => c.Value.Split(':', 3))
            .Where(p => p.Length == 3 && Guid.TryParse(p[1], out _))
            .Select(p => (p[0], Guid.Parse(p[1]), p[2]));

    public IReadOnlyList<Guid> PartnerIds(string kind) => Partners().Where(p => p.Kind == kind).Select(p => p.Id).Distinct().ToList();

    public bool ActsFor(string kind, Guid partnerId) => Partners().Any(p => p.Kind == kind && p.Id == partnerId);

    public bool HasPartnerRole(string kind, Guid partnerId, params string[] roles) =>
        Partners().Any(p => p.Kind == kind && p.Id == partnerId && roles.Contains(p.Role));
}

internal sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public const string RoleClaim = "role";
    public const string PartnerClaim = "partner";

    private PrincipalUser User => new(accessor.HttpContext?.User ?? throw new InvalidOperationException("No HTTP context."));

    public Guid Id => User.Id;
    public bool IsInRole(string role) => User.IsInRole(role);
    public IReadOnlyList<Guid> PartnerIds(string kind) => User.PartnerIds(kind);
    public bool ActsFor(string kind, Guid partnerId) => User.ActsFor(kind, partnerId);
    public bool HasPartnerRole(string kind, Guid partnerId, params string[] roles) => User.HasPartnerRole(kind, partnerId, roles);
}

/// <summary>
/// Whether an account may still act. Access tokens live 15 minutes, so for staff and riders (whose actions touch money, medicines and
/// other people) the API asks this on every request, remembering the answer for <see cref="Ttl"/>. Identity implements it.
/// </summary>
public interface IAccountStatus
{
    TimeSpan Ttl { get; }
    Task<bool> IsActiveAsync(Guid userId, CancellationToken ct);
    /// <summary>Forget the remembered answer, so a suspension takes effect at once on this instance.</summary>
    void Forget(Guid userId);
}

public static class AuthSetup
{
    /// <summary>Roles whose tokens are re-checked against the account on every request. Patients are not: a short-lived token is enough.</summary>
    private static readonly string[] CheckedRoles =
        [Roles.Rider, Roles.Admin, Roles.Finance, Roles.ClinicalReviewer, Roles.PharmacyOwner, Roles.Pharmacist, Roles.PharmacyStaff, Roles.Doctor, Roles.LabStaff];

    public static IServiceCollection AddPlatformAuth(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<JwtOptions>().Bind(config.GetSection(JwtOptions.Section))
            .Validate(o => o.SigningKey.Length > 0 && Convert.FromBase64String(o.SigningKey).Length >= 32,
                "Jwt:SigningKey must be base64 of at least 32 bytes.")
            .ValidateOnStart();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddSingleton<ITokenService, TokenService>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
            {
                var o = jwt.Value;
                bearer.MapInboundClaims = false;
                // Browsers cannot set headers on WebSocket upgrades; SignalR sends the token as ?access_token= on hub routes only.
                bearer.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async ctx =>
                    {
                        var principal = ctx.Principal;
                        if (principal is null || !CheckedRoles.Any(r => principal.HasClaim(CurrentUser.RoleClaim, r))) return;
                        var status = ctx.HttpContext.RequestServices.GetService<IAccountStatus>();
                        if (status is null || !Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId)) return;
                        if (!await status.IsActiveAsync(userId, ctx.HttpContext.RequestAborted))
                            ctx.Fail("This account is suspended or closed.");
                    },
                    OnMessageReceived = ctx =>
                    {
                        var token = ctx.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.Value?.Contains("/hubs/", StringComparison.Ordinal) == true)
                            ctx.Token = token;
                        return Task.CompletedTask;
                    }
                };
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = o.Issuer,
                    ValidAudience = o.Audience,
                    IssuerSigningKey = o.Key(),
                    NameClaimType = JwtRegisteredClaimNames.Sub,
                    RoleClaimType = CurrentUser.RoleClaim,
                    ClockSkew = TimeSpan.FromSeconds(30)
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Customer, p => p.RequireAuthenticatedUser())
            .AddPolicy(Policies.PharmacyStaff, p => p.RequireRole(Roles.PharmacyOwner, Roles.Pharmacist, Roles.PharmacyStaff))
            .AddPolicy(Policies.Pharmacist, p => p.RequireRole(Roles.PharmacyOwner, Roles.Pharmacist))
            .AddPolicy(Policies.Rider, p => p.RequireRole(Roles.Rider))
            .AddPolicy(Policies.Admin, p => p.RequireRole(Roles.Admin))
            .AddPolicy(Policies.Finance, p => p.RequireRole(Roles.Admin, Roles.Finance))
            .AddPolicy(Policies.Doctor, p => p.RequireRole(Roles.Doctor))
            .AddPolicy(Policies.LabStaff, p => p.RequireRole(Roles.LabStaff))
            .AddPolicy(Policies.ClinicalReviewer, p => p.RequireRole(Roles.Admin, Roles.ClinicalReviewer));

        return services;
    }

    /// <summary>Utility for dev/test: a fresh random signing key.</summary>
    public static string NewSigningKey() => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
}
