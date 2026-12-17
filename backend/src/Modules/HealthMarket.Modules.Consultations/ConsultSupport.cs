using System.Text.Json;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Dapper;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Integrations;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Consultations;

public sealed class ConsultationsOptions
{
    public const string Section = "Consultations";
    /// <summary>How long an unpaid booking holds its slot.</summary>
    public int HoldMinutes { get; set; } = 15;
    /// <summary>Patient cancellations at least this many hours before the start get a full refund. Deployment policy.</summary>
    public int FullRefundHoursBefore { get; set; } = 2;
    /// <summary>Refund (percent of fee) for later patient cancellations. Deployment policy; 0 = none.</summary>
    public int LateCancelRefundPercent { get; set; }
    /// <summary>Participants may join the chat/video this many minutes before the start.</summary>
    public int JoinMinutesBefore { get; set; } = 10;
    /// <summary>Video consults are bookable only when Daily is configured.</summary>
    public bool VideoEnabled { get; set; }
    public string DailyApiKey { get; set; } = "";
    public string DailyBaseUrl { get; set; } = "https://api.daily.co/v1";
}

internal static class ConsultTime
{
    public static readonly TimeZoneInfo DefaultTz = TimeZoneInfo.FindSystemTimeZoneById("Africa/Lagos");

    public static DateTimeOffset ToUtc(DateOnly date, TimeOnly time, TimeZoneInfo? tz = null)
    {
        var zone = tz ?? DefaultTz;
        return new DateTimeOffset(date.ToDateTime(time), zone.GetUtcOffset(date.ToDateTime(time))).ToUniversalTime();
    }

    public static DateOnly LocalDate(DateTimeOffset t, TimeZoneInfo? tz = null) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, tz ?? DefaultTz).DateTime);
}

public sealed record Slot(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

internal sealed class SlotService(IDbConnectionFactory db, TimeProvider clock, IOptions<DeploymentOptions> deployment)
{
    /// <summary>Bookings must start at least this far ahead; slots sooner than that are not offered.</summary>
    public const int MinLeadMinutes = 10;

    /// <summary>Free slots for one local calendar day: weekly availability minus live bookings, future only.</summary>
    public async Task<List<Slot>> FreeSlotsAsync(Guid doctorId, DateOnly date, CancellationToken ct)
    {
        var tz = deployment.Value.ResolveTimeZone();
        await using var conn = await db.OpenAsync(ct);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition("""
            SELECT start_time, end_time, slot_minutes FROM consult.availability WHERE doctor_id = @doctorId AND weekday = @weekday ORDER BY start_time;
            SELECT starts_at, ends_at FROM consult.booking
            WHERE doctor_id = @doctorId AND status NOT IN ('cancelled', 'no_show', 'expired') AND starts_at < @dayEnd AND ends_at > @dayStart;
            """, new
        {
            doctorId, weekday = (short)date.DayOfWeek,
            dayStart = ConsultTime.ToUtc(date, TimeOnly.MinValue, tz), dayEnd = ConsultTime.ToUtc(date.AddDays(1), TimeOnly.MinValue, tz)
        }, cancellationToken: ct));

        var windows = (await multi.ReadAsync<(TimeOnly Start, TimeOnly End, short Minutes)>()).ToList();
        var booked = (await multi.ReadAsync<Slot>()).ToList();
        var earliest = clock.GetUtcNow().AddMinutes(MinLeadMinutes);
        var free = new List<Slot>();
        foreach (var w in windows)
            for (var t = w.Start.ToTimeSpan(); t + TimeSpan.FromMinutes(w.Minutes) <= w.End.ToTimeSpan(); t += TimeSpan.FromMinutes(w.Minutes))
            {
                var start = ConsultTime.ToUtc(date, TimeOnly.FromTimeSpan(t), tz);
                var end = start.AddMinutes(w.Minutes);
                if (start > earliest && !booked.Any(b => b.StartsAt < end && b.EndsAt > start)) free.Add(new Slot(start, end));
            }
        return free;
    }
}

internal sealed record BookingRow(Guid Id, Guid DoctorId, Guid DoctorUserId, Guid PatientId, string Status, string Mode,
                                  DateTimeOffset StartsAt, DateTimeOffset EndsAt, long FeeKobo, DateTimeOffset? ExpiresAt);

internal static class Bookings
{
    public const string SelectRow = """
        SELECT b.id, b.doctor_id, d.user_id AS doctor_user_id, b.patient_id, b.status, b.mode, b.starts_at, b.ends_at, b.fee_kobo, b.expires_at
        FROM consult.booking b JOIN consult.doctor d ON d.id = b.doctor_id
        """;

    /// <summary>Patient or the booked doctor; otherwise null.</summary>
    public static string? RoleOf(BookingRow b, ICurrentUser me) =>
        b.PatientId == me.Id ? "patient" : me.HasPartnerRole(PartnerKinds.Doctor, b.DoctorId, Roles.Doctor) ? "doctor" : null;
}

internal sealed class ConsultPayableSource(IDbConnectionFactory db, TimeProvider clock) : IPayableSource
{
    public string Kind => PayableKinds.Consult;

    public async Task<PayableInfo?> GetAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<(Guid Id, Guid PatientId, Guid DoctorId, string? Subaccount, string Status, long FeeKobo, DateTimeOffset? ExpiresAt)>(
            new CommandDefinition("""
                SELECT b.id, b.patient_id, b.doctor_id, d.gateway_subaccount, b.status, b.fee_kobo, b.expires_at
                FROM consult.booking b JOIN consult.doctor d ON d.id = b.doctor_id WHERE b.id = @id
                """, new { id }, cancellationToken: ct));
        if (b == default) return null;
        var awaiting = b.Status == "pending_payment" && b.ExpiresAt > clock.GetUtcNow();
        return new PayableInfo(Kind, b.Id, b.PatientId, "doctor", b.DoctorId, b.Subaccount, b.Status, awaiting, b.FeeKobo, 0, 0, b.FeeKobo);
    }
}

/// <summary>Payment confirmed: the slot is booked. If the hold had already lapsed or was cancelled, refund in full.</summary>
internal sealed class ConfirmPaidConsult(IDbConnectionFactory db, IOutbox outbox) : IIntegrationEventHandler<PayablePaid>
{
    public async Task HandleAsync(PayablePaid e, CancellationToken ct)
    {
        if (e.Kind != PayableKinds.Consult) return;
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(
            Bookings.SelectRow + " WHERE b.id = @PayableId FOR UPDATE OF b", e, tx, cancellationToken: ct));
        if (b is null) return;

        if (b.Status == "pending_payment")
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE consult.booking SET status = 'confirmed', expires_at = NULL WHERE id = @Id", b, tx, cancellationToken: ct));
            await outbox.EnqueueAsync(conn, tx, new ConsultConfirmed(b.Id, b.PatientId, b.DoctorUserId, b.StartsAt, b.Mode), ct);
        }
        else if (b.Status is "expired" or "cancelled")
        {
            // Paid after the hold lapsed (or after cancelling): the slot may be gone, so return the money.
            await outbox.EnqueueAsync(conn, tx, new PayableCancelled(PayableKinds.Consult, b.Id, e.AmountKobo, $"Payment arrived after booking was {b.Status}"), ct);
        }
        await tx.CommitAsync(ct);
    }
}

/// <summary>Releases unpaid holds and sends one reminder an hour before each confirmed consult.</summary>
internal sealed class ConsultHousekeeping(IDbConnectionFactory db, IOutbox outbox, IOptions<WorkerOptions> workers, ILogger<ConsultHousekeeping> log)
    : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(1);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE consult.booking SET status = 'expired' WHERE status = 'pending_payment' AND expires_at < now()", cancellationToken: ct));

        await using var tx = await conn.BeginTransactionAsync(ct);
        var due = (await conn.QueryAsync<BookingRow>(new CommandDefinition(Bookings.SelectRow + """
             WHERE b.status = 'confirmed' AND b.reminded_at IS NULL AND b.starts_at BETWEEN now() AND now() + interval '60 minutes'
             ORDER BY b.starts_at LIMIT 200 FOR UPDATE OF b SKIP LOCKED
            """, transaction: tx, cancellationToken: ct))).AsList();
        foreach (var b in due)
        {
            await conn.ExecuteAsync(new CommandDefinition("UPDATE consult.booking SET reminded_at = now() WHERE id = @Id", b, tx, cancellationToken: ct));
            await outbox.EnqueueAsync(conn, tx, new ConsultReminderDue(b.Id, b.PatientId, b.DoctorUserId, b.StartsAt, b.Mode), ct);
        }
        await tx.CommitAsync(ct);
    }
}

/// <summary>
/// Real-time consult chat and built-in video signalling. Clients connect with their access token (query string access_token for
/// WebSockets) and join a consult they take part in; new messages arrive as "message".
/// Messages are posted through the REST endpoint so they are stored before they are broadcast.
/// For a built-in video call the two apps pass each other what they need to connect (session descriptions, network candidates,
/// "I am here", "I left") with <see cref="Signal"/>: it is handed to the other participant as "signal" and never stored. The call's
/// sound and picture do not pass through this server: they go directly between the two apps (or through the relay), encrypted.
/// </summary>
[Authorize]
internal sealed class ConsultHub(IDbConnectionFactory db, IOptions<ConsultationsOptions> options, TimeProvider clock) : Hub
{
    /// <summary>The largest signal accepted: session descriptions are a few thousand characters.</summary>
    public const int MaxSignalChars = 20_000;
    private static readonly HashSet<string> SignalTypes = ["hello", "ready", "offer", "answer", "candidate", "restart", "state", "bye"];

    private sealed record Joined(string Role, bool Video, DateTimeOffset OpensAt, DateTimeOffset ClosesAt);

    public static string Group(Guid bookingId) => $"consult:{bookingId:N}";

    public async Task Join(Guid bookingId)
    {
        var me = new PrincipalUser(Context.User!);
        await using var conn = await db.OpenAsync(Context.ConnectionAborted);
        var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(
            Bookings.SelectRow + " WHERE b.id = @bookingId", new { bookingId }, cancellationToken: Context.ConnectionAborted));
        if (b is null || Bookings.RoleOf(b, me) is not { } role) throw new HubException("Consult not found.");
        Context.Items[bookingId] = new Joined(role, b.Mode == "video", b.StartsAt.AddMinutes(-options.Value.JoinMinutesBefore), b.EndsAt.AddMinutes(30));
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(bookingId), Context.ConnectionAborted);
    }

    public Task Leave(Guid bookingId)
    {
        Context.Items.Remove(bookingId);
        return Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(bookingId));
    }

    /// <summary>Hands one call-setup message to the other participant of a video consult this connection has joined.</summary>
    public async Task Signal(Guid bookingId, JsonElement data)
    {
        if (!Context.Items.TryGetValue(bookingId, out var j) || j is not Joined joined) throw new HubException("Join the consult first.");
        if (!joined.Video) throw new HubException("This consult is not a video consult.");
        var now = clock.GetUtcNow();
        if (now < joined.OpensAt || now > joined.ClosesAt) throw new HubException("The video call is not open.");
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
            || !SignalTypes.Contains(type.GetString()!) || data.GetRawText().Length > MaxSignalChars)
            throw new HubException("That is not a call message.");
        await Clients.OthersInGroup(Group(bookingId)).SendAsync("signal", new { consultId = bookingId, from = joined.Role, data }, Context.ConnectionAborted);
    }

    /// <summary>A dropped connection tells the other person at once, so their screen says "reconnecting" instead of a frozen picture.</summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        foreach (var (key, value) in Context.Items)
            if (key is Guid bookingId && value is Joined { Video: true } joined)
                await Clients.OthersInGroup(Group(bookingId)).SendAsync("signal", new { consultId = bookingId, from = joined.Role, data = new { type = "gone" } });
        await base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// Daily (daily.co) video: one private room per consult, short-lived meeting tokens per participant.
/// Endpoints and fields per Daily's REST reference (POST /rooms, GET /rooms/:name, POST /meeting-tokens).
/// </summary>
internal sealed class DailyVideo(IHttpClientFactory clients, IIntegrationSettings settings)
{
    public const string HttpClientName = "daily";

    /// <summary>Sends one request with the Daily key and address in force right now (set in the console or the server's settings).</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var baseUrl = (settings.Get(IntegrationCatalog.Daily, "baseUrl") ?? "https://api.daily.co/v1").TrimEnd('/');
        var key = settings.Get(IntegrationCatalog.Daily, "apiKey") ?? throw new HttpRequestException("Daily is not set up: add its API key in the operations console.");
        using var request = new HttpRequestMessage(method, $"{baseUrl}/{path}") { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        return await clients.CreateClient(HttpClientName).SendAsync(request, ct);
    }

    public async Task<(string Name, string Url)> EnsureRoomAsync(string name, DateTimeOffset nbf, DateTimeOffset exp, CancellationToken ct)
    {
        using (var created = await SendAsync(HttpMethod.Post, "rooms", new
        {
            name, privacy = "private",
            properties = new { nbf = nbf.ToUnixTimeSeconds(), exp = exp.ToUnixTimeSeconds(), max_participants = 2, eject_at_room_exp = true }
        }, ct))
        {
            if (created.IsSuccessStatusCode)
            {
                var room = await created.Content.ReadFromJsonAsync<Room>(ct);
                return (room!.Name, room.Url);
            }
        }
        // Not created (e.g. it already exists from an earlier attempt): use it if it is there.
        using var existing = await SendAsync(HttpMethod.Get, $"rooms/{Uri.EscapeDataString(name)}", null, ct);
        if (!existing.IsSuccessStatusCode)
            throw new HttpRequestException($"Daily room '{name}' could not be created or read ({(int)existing.StatusCode}).");
        var found = await existing.Content.ReadFromJsonAsync<Room>(ct);
        return (found!.Name, found.Url);
    }

    public async Task<string> TokenAsync(string roomName, Guid userId, string userName, bool isOwner, DateTimeOffset exp, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Post, "meeting-tokens", new
        {
            properties = new
            {
                room_name = roomName, user_id = userId.ToString("D"), user_name = userName, is_owner = isOwner,
                exp = exp.ToUnixTimeSeconds(), eject_at_token_exp = true
            }
        }, ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"Daily meeting token failed ({(int)res.StatusCode}): {await res.Content.ReadAsStringAsync(ct)}");
        return (await res.Content.ReadFromJsonAsync<TokenResponse>(ct))!.Token;
    }

    private sealed record Room(string Name, string Url);
    private sealed record TokenResponse([property: JsonPropertyName("token")] string Token);
}
