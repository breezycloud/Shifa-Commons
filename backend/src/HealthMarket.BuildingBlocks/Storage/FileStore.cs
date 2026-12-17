using System.Security.Cryptography;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace HealthMarket.BuildingBlocks.Storage;

/// <summary>
/// Storage for sensitive documents (prescriptions, lab results). Content is encrypted before it
/// leaves the process, so the storage backend never holds plaintext health data.
/// </summary>
public interface ISecureFileStore
{
    Task<string> SaveAsync(Stream content, string contentType, CancellationToken ct);
    Task<(Stream Content, string ContentType)?> OpenAsync(string key, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}

public sealed class FileStoreOptions
{
    public const string Section = "FileStore";
    /// <summary>"s3" (any S3-compatible service: AWS S3, Cloudflare R2, DigitalOcean Spaces, MinIO) or "local" (single node, persistent volume).</summary>
    public string Provider { get; set; } = "s3";
    public string RootPath { get; set; } = "./.data/files";
    /// <summary>Base64 AES-256 key. Use a KMS-managed key in production.</summary>
    public string EncryptionKey { get; set; } = "";
    public long MaxBytes { get; set; } = 10 * 1024 * 1024;

    public string S3BucketName { get; set; } = "";
    /// <summary>AWS region (e.g. af-south-1). Ignored when S3ServiceUrl is set.</summary>
    public string S3Region { get; set; } = "";
    /// <summary>Endpoint for non-AWS S3-compatible services (e.g. https://&lt;account&gt;.r2.cloudflarestorage.com).</summary>
    public string S3ServiceUrl { get; set; } = "";
    public bool S3ForcePathStyle { get; set; }
    /// <summary>Leave empty to use the platform's default credential chain (instance role, environment variables).</summary>
    public string S3AccessKey { get; set; } = "";
    public string S3SecretKey { get; set; } = "";
}

/// <summary>Where sealed bytes live. Implementations never see plaintext.</summary>
internal interface IBlobBackend
{
    Task PutAsync(string key, byte[] sealedBytes, string contentType, CancellationToken ct);
    Task<(byte[] SealedBytes, string ContentType)?> GetAsync(string key, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}

/// <summary>AES-256-GCM around any backend. Layout: [12-byte nonce][16-byte tag][ciphertext].</summary>
internal sealed class EncryptedFileStore(IBlobBackend backend, IOptions<FileStoreOptions> options) : ISecureFileStore
{
    public async Task<string> SaveAsync(Stream content, string contentType, CancellationToken ct)
    {
        var o = options.Value;
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        if (buffer.Length > o.MaxBytes) throw new InvalidOperationException("File too large.");

        var plain = buffer.ToArray();
        var sealedBytes = new byte[12 + 16 + plain.Length];
        RandomNumberGenerator.Fill(sealedBytes.AsSpan(0, 12));
        using (var aes = new AesGcm(Convert.FromBase64String(o.EncryptionKey), 16))
            aes.Encrypt(sealedBytes.AsSpan(0, 12), plain, sealedBytes.AsSpan(28), sealedBytes.AsSpan(12, 16));
        CryptographicOperations.ZeroMemory(plain);

        var key = $"{DateTime.UtcNow:yyyy/MM}/{Guid.CreateVersion7():N}";
        await backend.PutAsync(key, sealedBytes, contentType, ct);
        return key;
    }

    public async Task<(Stream Content, string ContentType)?> OpenAsync(string key, CancellationToken ct)
    {
        Validate(key);
        var blob = await backend.GetAsync(key, ct);
        if (blob is null) return null;
        var all = blob.Value.SealedBytes;
        var plain = new byte[all.Length - 28];
        using (var aes = new AesGcm(Convert.FromBase64String(options.Value.EncryptionKey), 16))
            aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), plain);
        return (new MemoryStream(plain, writable: false), blob.Value.ContentType);
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        Validate(key);
        return backend.DeleteAsync(key, ct);
    }

    private static void Validate(string key)
    {
        if (key.Contains("..", StringComparison.Ordinal) || key.StartsWith('/')) throw new ArgumentException("Invalid key.", nameof(key));
    }
}

internal sealed class LocalBlobBackend(IOptions<FileStoreOptions> options) : IBlobBackend
{
    public async Task PutAsync(string key, byte[] sealedBytes, string contentType, CancellationToken ct)
    {
        var path = PathFor(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, sealedBytes, ct);
        await File.WriteAllTextAsync(path + ".type", contentType, ct);
    }

    public async Task<(byte[] SealedBytes, string ContentType)?> GetAsync(string key, CancellationToken ct)
    {
        var path = PathFor(key);
        if (!File.Exists(path)) return null;
        return (await File.ReadAllBytesAsync(path, ct), await File.ReadAllTextAsync(path + ".type", ct));
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        var path = PathFor(key);
        File.Delete(path);
        File.Delete(path + ".type");
        return Task.CompletedTask;
    }

    private string PathFor(string key) => Path.Combine(options.Value.RootPath, key.Replace('/', Path.DirectorySeparatorChar));
}

internal sealed class S3BlobBackend : IBlobBackend, IDisposable
{
    private const string TypeMetadata = "original-content-type";
    private readonly AmazonS3Client _s3;
    private readonly string _bucket;

    public S3BlobBackend(IOptions<FileStoreOptions> options)
    {
        var o = options.Value;
        var config = new AmazonS3Config { ForcePathStyle = o.S3ForcePathStyle };
        if (o.S3ServiceUrl.Length > 0) config.ServiceURL = o.S3ServiceUrl;
        else config.RegionEndpoint = RegionEndpoint.GetBySystemName(o.S3Region);
        _s3 = o.S3AccessKey.Length > 0
            ? new AmazonS3Client(new BasicAWSCredentials(o.S3AccessKey, o.S3SecretKey), config)
            : new AmazonS3Client(config);
        _bucket = o.S3BucketName;
    }

    public async Task PutAsync(string key, byte[] sealedBytes, string contentType, CancellationToken ct)
    {
        using var stream = new MemoryStream(sealedBytes, writable: false);
        var request = new PutObjectRequest { BucketName = _bucket, Key = key, InputStream = stream, ContentType = "application/octet-stream" };
        request.Metadata[TypeMetadata] = contentType;
        await _s3.PutObjectAsync(request, ct);
    }

    public async Task<(byte[] SealedBytes, string ContentType)?> GetAsync(string key, CancellationToken ct)
    {
        try
        {
            using var res = await _s3.GetObjectAsync(new GetObjectRequest { BucketName = _bucket, Key = key }, ct);
            using var buffer = new MemoryStream();
            await res.ResponseStream.CopyToAsync(buffer, ct);
            return (buffer.ToArray(), res.Metadata[TypeMetadata] ?? "application/octet-stream");
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task DeleteAsync(string key, CancellationToken ct) =>
        _s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucket, Key = key }, ct);

    public void Dispose() => _s3.Dispose();
}
