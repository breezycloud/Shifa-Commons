namespace HealthMarket.BuildingBlocks.Storage;

public static class FileSniffer
{
    /// <summary>Content type from magic bytes. The client's Content-Type header is never trusted.</summary>
    public static string? Detect(ReadOnlySpan<byte> h) => h switch
    {
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0x25, 0x50, 0x44, 0x46, ..] => "application/pdf",
        _ => null
    };

    /// <summary>Reads the first bytes of an upload to detect its type, then rewinds.</summary>
    public static async Task<string?> DetectAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[8];
        var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        stream.Position = 0;
        return Detect(header.AsSpan(0, read));
    }
}
