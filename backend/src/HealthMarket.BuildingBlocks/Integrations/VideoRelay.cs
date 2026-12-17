using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace HealthMarket.BuildingBlocks.Integrations;

/// <summary>Which service video consults run on, as chosen by the platform admin.</summary>
public static class VideoProviders
{
    public const string Daily = "daily", BuiltIn = "builtin";

    /// <summary>The service new video calls use right now, or null when video cannot be offered (Daily chosen but not set up).</summary>
    public static string? Current(IIntegrationSettings settings) => settings.Get(IntegrationCatalog.Video, "provider") switch
    {
        BuiltIn => BuiltIn,
        _ => settings.IsConfigured(IntegrationCatalog.Daily) ? Daily : null
    };

    /// <summary>Whether this service can carry a call right now.</summary>
    public static bool Usable(IIntegrationSettings settings, string provider) =>
        provider == BuiltIn || (provider == Daily && settings.IsConfigured(IntegrationCatalog.Daily));
}

public sealed record IceServer(string[] Urls, string? Username = null, string? Credential = null);

/// <summary>
/// The relay (TURN) and address-discovery (STUN) servers the built-in video calls use. Relay credentials are short-lived and made per
/// person from the relay's shared secret (the "TURN REST API" scheme coturn calls use-auth-secret): the username is "expiry:user" and
/// the password is base64(HMAC-SHA1(secret, username)), so the secret itself never leaves the server.
/// </summary>
public static class VideoRelay
{
    public static string[] Urls(string? list) =>
        (list ?? "").Split([',', ' ', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static (string Username, string Credential) Credentials(string secret, string user, DateTimeOffset expires)
    {
        var username = $"{expires.ToUnixTimeSeconds()}:{user}";
        return (username, Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(username))));
    }

    public static IReadOnlyList<IceServer> IceServers(IIntegrationSettings settings, Guid userId, DateTimeOffset expires)
    {
        var servers = new List<IceServer>();
        if (Urls(settings.Get(IntegrationCatalog.Video, "stunUrls")) is { Length: > 0 } stun) servers.Add(new IceServer(stun));
        var turn = Urls(settings.Get(IntegrationCatalog.Video, "turnUrls"));
        if (turn.Length > 0 && settings.Get(IntegrationCatalog.Video, "turnSecret") is { Length: > 0 } secret)
        {
            var (username, credential) = Credentials(secret, userId.ToString("N"), expires);
            servers.Add(new IceServer(turn, username, credential));
        }
        return servers;
    }

    public static bool HasRelay(IIntegrationSettings settings) =>
        Urls(settings.Get(IntegrationCatalog.Video, "turnUrls")).Length > 0 && !string.IsNullOrEmpty(settings.Get(IntegrationCatalog.Video, "turnSecret"));

    /// <summary>host and port of the first relay address that can be checked over UDP (turn:host[:port], not ?transport=tcp, not turns:), or null.</summary>
    public static (string Host, int Port)? UdpEndpoint(IEnumerable<string> urls)
    {
        foreach (var url in urls)
        {
            if (!url.StartsWith("turn:", StringComparison.OrdinalIgnoreCase) || url.Contains("transport=tcp", StringComparison.OrdinalIgnoreCase)) continue;
            var address = url[5..].Split('?')[0];
            var colon = address.LastIndexOf(':');
            if (colon > 0 && int.TryParse(address[(colon + 1)..], out var port)) return (address[..colon], port);
            return (address, 3478);
        }
        return null;
    }

    /// <summary>
    /// Asks the relay for an allocation with a credential made from the secret, exactly as a caller's app would (RFC 8656 over UDP), then
    /// releases it at once. Tells a wrong secret apart from a relay that does not answer.
    /// </summary>
    public static async Task<ProbeResult> CheckAsync(string host, int port, string secret, CancellationToken ct)
    {
        var (username, password) = Credentials(secret, "check", DateTimeOffset.UtcNow.AddMinutes(5));
        using var udp = new UdpClient();
        try
        {
            udp.Connect(host, port);
            var first = await Exchange(udp, Stun.Build(Stun.Allocate, [Stun.RequestedTransportUdp]), ct);
            if (first is null) return new ProbeResult(false, $"The relay at {host}:{port} did not answer. Check the address, that it is running, and that UDP port {port} is open.");
            if (first.Type == Stun.AllocateOk) return new ProbeResult(false, "The relay hands out allocations without asking who is calling. Turn on use-auth-secret on it, or anyone can use it.");
            if (first.ErrorCode != 401 || first.Realm is null || first.Nonce is null)
                return new ProbeResult(false, $"The relay at {host}:{port} answered, but not like a TURN relay that asks for a password (code {first.ErrorCode}).");

            var key = MD5.HashData(Encoding.UTF8.GetBytes($"{username}:{first.Realm}:{password}"));
            (ushort, byte[])[] auth = [(Stun.Username, Encoding.UTF8.GetBytes(username)), (Stun.RealmAttr, Encoding.UTF8.GetBytes(first.Realm)), (Stun.NonceAttr, Encoding.UTF8.GetBytes(first.Nonce))];
            var second = await Exchange(udp, Stun.Build(Stun.Allocate, [Stun.RequestedTransportUdp, .. auth], key), ct);
            if (second is null) return new ProbeResult(false, $"The relay at {host}:{port} stopped answering part-way through the check. Try again.");
            if (second.Type != Stun.AllocateOk)
                return new ProbeResult(false, second.ErrorCode is 401 or 431 or 441
                    ? "The relay did not accept the shared secret. It must match static-auth-secret in the relay's settings."
                    : $"The relay refused to carry a call (code {second.ErrorCode}).");
            // Hand the allocation straight back (a refresh with a lifetime of 0).
            await Exchange(udp, Stun.Build(Stun.Refresh, [(Stun.Lifetime, new byte[4]), .. auth], key), ct);
            return new ProbeResult(true, $"The relay at {host}:{port} accepted the secret and can carry calls.");
        }
        catch (SocketException)
        {
            return new ProbeResult(false, $"We could not reach a relay at {host}:{port}. Check the address.");
        }
    }

    private static async Task<Stun.Message?> Exchange(UdpClient udp, byte[] request, CancellationToken ct)
    {
        // UDP may drop a packet: ask up to three times, a second apart.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await udp.SendAsync(request, ct);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(TimeSpan.FromSeconds(1));
            try
            {
                while (true)
                {
                    var reply = await udp.ReceiveAsync(wait.Token);
                    if (Stun.Parse(reply.Buffer) is { } m && m.TransactionId.AsSpan().SequenceEqual(request.AsSpan(8, 12))) return m;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
        return null;
    }
}

/// <summary>The few STUN/TURN messages the relay check needs (RFC 8489 framing, long-term credentials).</summary>
public static class Stun
{
    public const ushort Allocate = 0x0003, AllocateOk = 0x0103, AllocateError = 0x0113, Refresh = 0x0004, RefreshOk = 0x0104;
    public const ushort Username = 0x0006, MessageIntegrity = 0x0008, ErrorCodeAttr = 0x0009, RealmAttr = 0x0014, NonceAttr = 0x0015, RequestedTransport = 0x0019, Lifetime = 0x000D;
    private const uint Cookie = 0x2112A442;
    public static readonly (ushort, byte[]) RequestedTransportUdp = (RequestedTransport, [17, 0, 0, 0]);

    public sealed record Message(ushort Type, byte[] TransactionId, int ErrorCode, string? Realm, string? Nonce, string? User, byte[]? Integrity, int IntegrityOffset);

    public static byte[] Build(ushort type, (ushort Type, byte[] Value)[] attributes, byte[]? integrityKey = null, byte[]? transactionId = null)
    {
        var body = new List<byte>();
        foreach (var (t, v) in attributes)
        {
            body.AddRange([(byte)(t >> 8), (byte)t, (byte)(v.Length >> 8), (byte)v.Length]);
            body.AddRange(v);
            body.AddRange(new byte[(4 - v.Length % 4) % 4]);
        }
        var message = new byte[20 + body.Count + (integrityKey is null ? 0 : 24)];
        BinaryPrimitives.WriteUInt16BigEndian(message, type);
        // The length covers the integrity attribute while it is being signed.
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)(message.Length - 20));
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), Cookie);
        (transactionId ?? RandomNumberGenerator.GetBytes(12)).CopyTo(message, 8);
        body.CopyTo(message, 20);
        if (integrityKey is not null)
        {
            var at = 20 + body.Count;
            BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(at), MessageIntegrity);
            BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(at + 2), 20);
            HMACSHA1.HashData(integrityKey, message.AsSpan(0, at)).CopyTo(message, at + 4);
        }
        return message;
    }

    public static Message? Parse(byte[] data)
    {
        if (data.Length < 20 || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)) != Cookie) return null;
        var end = Math.Min(data.Length, 20 + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)));
        int error = 0, integrityAt = -1;
        string? realm = null, nonce = null, user = null;
        byte[]? integrity = null;
        for (var at = 20; at + 4 <= end;)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + 2));
            if (at + 4 + length > end) break;
            var value = data.AsSpan(at + 4, length);
            switch (type)
            {
                case ErrorCodeAttr when length >= 4: error = (value[2] & 7) * 100 + value[3]; break;
                case RealmAttr: realm = Encoding.UTF8.GetString(value); break;
                case NonceAttr: nonce = Encoding.UTF8.GetString(value); break;
                case Username: user = Encoding.UTF8.GetString(value); break;
                case MessageIntegrity: integrity = value.ToArray(); integrityAt = at; break;
            }
            at += 4 + length + (4 - length % 4) % 4;
        }
        return new Message(BinaryPrimitives.ReadUInt16BigEndian(data), data[8..20], error, realm, nonce, user, integrity, integrityAt);
    }

    /// <summary>Whether a received message's integrity attribute was made with this key (for a relay, or a test standing in for one).</summary>
    public static bool IntegrityValid(byte[] data, Message m, byte[] key)
    {
        if (m.Integrity is null || m.IntegrityOffset < 0) return false;
        var copy = data[..m.IntegrityOffset];
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(2), (ushort)(m.IntegrityOffset + 24 - 20));
        return CryptographicOperations.FixedTimeEquals(HMACSHA1.HashData(key, copy), m.Integrity);
    }

    public static byte[] ErrorCode(int code) => [0, 0, (byte)(code / 100), (byte)(code % 100)];
}
