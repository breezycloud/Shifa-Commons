using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Identity;

internal sealed class OtpCodes(IOptions<IdentityOptions> options, IHostEnvironment env)
{
    public string NewCode()
    {
        var fixedCode = options.Value.DevFixedCode;
        if (!string.IsNullOrEmpty(fixedCode) && (env.IsDevelopment() || env.IsEnvironment("Testing")))
            return fixedCode;
        return RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>HMAC(pepper, phone:code). A leaked table alone cannot be brute-forced offline.</summary>
    public byte[] Hash(string phoneE164, string code) =>
        HMACSHA256.HashData(Convert.FromBase64String(options.Value.OtpPepper), Encoding.UTF8.GetBytes($"{phoneE164}:{code}"));

    public static bool Matches(byte[] expected, byte[] actual) => CryptographicOperations.FixedTimeEquals(expected, actual);

    public static (string Token, byte[] Hash) NewRefreshToken()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (token, HashRefresh(token));
    }

    public static byte[] HashRefresh(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
