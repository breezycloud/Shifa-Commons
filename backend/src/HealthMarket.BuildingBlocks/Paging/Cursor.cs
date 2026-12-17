using System.Buffers.Text;
using System.Text;

namespace HealthMarket.BuildingBlocks.Paging;

/// <summary>
/// Keyset pagination cursor over (created_at, id). Opaque to clients.
/// Queries use <c>WHERE (created_at, id) &lt; (@at, @id) ORDER BY created_at DESC, id DESC</c>, never OFFSET.
/// </summary>
public readonly record struct Cursor(DateTimeOffset At, Guid Id)
{
    public string Encode() =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{At.ToUnixTimeMilliseconds()}|{Id:N}"));

    public static Cursor? Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(value)).Split('|');
            return new Cursor(DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(parts[0])), Guid.ParseExact(parts[1], "N"));
        }
        catch (FormatException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }
}

public sealed record Page<T>(IReadOnlyList<T> Items, string? Next);
