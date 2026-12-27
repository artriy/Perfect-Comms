using System;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class VoiceOfficialGuest
{
    internal const int HeaderBytes = 20;
    private const int LifetimeMs = 10_000;
    private readonly long _expires;
    private long _retryAt;
    private bool _sent;
    private VoiceRoster _invitation;

    internal int HostId => _invitation.HostId;
    internal Guid RequestId { get; } = Guid.NewGuid();

    private VoiceOfficialGuest(VoiceRoster roster, long now)
    {
        _invitation = roster;
        _expires = now + LifetimeMs;
    }

    internal static bool Accept(ref VoiceOfficialGuest? pending, VoiceRoster roster, int localId, Guid reply, long now)
    {
        if (!roster.Required || !roster.Active(roster.HostId) || !roster.Includes(localId) || roster.HostId == localId)
            return false;
        if (pending != null && (pending.HostId != roster.HostId || pending.Expired(now))) pending = null;
        if (pending != null && !roster.CanReplace(pending._invitation)) return false;
        if (reply == Guid.Empty)
        {
            if (pending == null) pending = new VoiceOfficialGuest(roster, now);
            else pending._invitation = roster;
            return false;
        }
        if (pending == null || !pending._sent || pending.RequestId != reply || !roster.Active(localId)) return false;
        pending = null;
        return true;
    }

    internal bool Expired(long now) => now >= _expires;
    internal bool Due(long now) => now >= _retryAt && !Expired(now);

    internal void RecordAttempt(long now, bool sent)
    {
        _sent |= sent;
        _retryAt = now + (sent ? 2000 : 250);
    }

    internal static void WriteHeader(Span<byte> destination, Guid id)
    {
        "PCJ1"u8.CopyTo(destination);
        id.TryWriteBytes(destination[4..HeaderBytes]);
    }

    internal static bool TryReadHeader(ReadOnlySpan<byte> payload, VoiceNetworkMode mode, out Guid id,
        out ReadOnlySpan<byte> body)
    {
        id = Guid.Empty;
        body = payload;
        if (payload.Length < HeaderBytes || !payload.StartsWith("PCJ1"u8)) return true;
        if (mode is not (VoiceNetworkMode.Registered or VoiceNetworkMode.AwaitingHost)) return false;
        id = new Guid(payload[4..HeaderBytes]);
        body = payload[HeaderBytes..];
        return id != Guid.Empty && !body.IsEmpty;
    }
}
