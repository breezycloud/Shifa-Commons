using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace HealthMarket.BuildingBlocks.Security;

public sealed class EncryptionOptions
{
    public const string Section = "Encryption";
    /// <summary>Base64 AES-256 key for column-level secrets (card authorizations, later clinical fields). KMS-managed in production.</summary>
    public string FieldKey { get; set; } = "";
}

/// <summary>Encrypts individual column values. Layout: [12-byte nonce][16-byte tag][ciphertext].</summary>
public interface IFieldEncryption
{
    byte[] Encrypt(string plaintext);
    string Decrypt(byte[] sealedValue);
    /// <summary>Keyed, deterministic hash for "have we stored this secret already?" lookups without decrypting.</summary>
    byte[] Fingerprint(string plaintext);
}

internal sealed class AesGcmFieldEncryption(IOptions<EncryptionOptions> options) : IFieldEncryption
{
    private byte[] Key => Convert.FromBase64String(options.Value.FieldKey);

    public byte[] Encrypt(string plaintext)
    {
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var output = new byte[12 + 16 + plain.Length];
        var nonce = output.AsSpan(0, 12);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Key, 16);
        aes.Encrypt(nonce, plain, output.AsSpan(28), output.AsSpan(12, 16));
        return output;
    }

    public string Decrypt(byte[] sealedValue)
    {
        var plain = new byte[sealedValue.Length - 28];
        using var aes = new AesGcm(Key, 16);
        aes.Decrypt(sealedValue.AsSpan(0, 12), sealedValue.AsSpan(28), sealedValue.AsSpan(12, 16), plain);
        return Encoding.UTF8.GetString(plain);
    }

    public byte[] Fingerprint(string plaintext) => HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(plaintext));
}
