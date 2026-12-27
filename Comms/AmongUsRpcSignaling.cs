using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace VoiceChatPlugin.VoiceChat;

internal enum SignalMsgType : byte
{
    Hello = 0,
    Offer = 1,
    Answer = 2,
    Candidate = 3,
    Bye = 4,
    IceMode = 5,
    Restart = 6,
    IceRestartRequest = 7,
    IceRestartOffer = 8,
}

internal readonly record struct SignalingSubscription(long Id)
{
    public bool IsValid => Id > 0;
}

internal static class AmongUsRpcSignaling
{
    internal const int MaxFrameBytes = VoiceProtocol.MaxSdpPayloadBytes + 128;
    private static readonly object SubscriberSync = new();
    private static readonly SignalingHelloMailbox DeferredHellos = new();
    private static Action<int, SignalMsgType, byte[]>? _subscriber;
    private static long _subscriberGeneration;

    internal static SignalingSubscription RegisterSubscriber(Action<int, SignalMsgType, byte[]> subscriber)
    {
        if (subscriber == null) throw new ArgumentNullException(nameof(subscriber));
        lock (SubscriberSync)
        {
            var generation = NextSubscriberGenerationLocked();
            var replaced = _subscriber != null;
            _subscriber = subscriber;
            VoiceDiagnostics.Log(
                "signaling.rpc.subscriber",
                $"action=register generation={generation} replaced={replaced.ToString().ToLowerInvariant()} deferredHellos={DeferredHellos.Count}");
            return new SignalingSubscription(generation);
        }
    }

    internal static void UnregisterSubscriber(SignalingSubscription subscription)
    {
        if (!subscription.IsValid) return;
        lock (SubscriberSync)
        {
            if (subscription.Id != _subscriberGeneration)
            {
                VoiceDiagnostics.Log(
                    "signaling.rpc.subscriber",
                    $"action=unregister-ignored generation={subscription.Id} currentGeneration={_subscriberGeneration} reason=stale-owner");
                return;
            }

            _subscriber = null;
            VoiceDiagnostics.Log(
                "signaling.rpc.subscriber",
                $"action=unregister generation={subscription.Id} deferredHellos={DeferredHellos.Count}");
        }
    }

    internal static void ReplayDeferredHellos(SignalingSubscription subscription)
    {
        if (!subscription.IsValid || !TryGetCurrentScope(out var scope)) return;

        Action<int, SignalMsgType, byte[]>? subscriber;
        lock (SubscriberSync)
        {
            if (subscription.Id != _subscriberGeneration) return;
            subscriber = _subscriber;
        }
        if (subscriber == null) return;

        var replay = DeferredHellos.Drain(
            scope,
            IsCurrentRosterClient,
            Environment.TickCount64,
            out var expired,
            out var wrongSession,
            out var absent);
        if (replay.Count == 0 && expired == 0 && wrongSession == 0 && absent == 0) return;

        VoiceDiagnostics.Log(
            "signaling.rpc.deferred-drain",
            $"generation={subscription.Id} replay={replay.Count} expired={expired} wrongSession={wrongSession} absent={absent}");

        for (var index = 0; index < replay.Count; index++)
        {
            var hello = replay[index];
            lock (SubscriberSync)
            {
                if (subscription.Id != _subscriberGeneration || _subscriber == null)
                {
                    // Drain removed the whole batch. If ownership changed during replay, restore
                    // every not-yet-dispatched Hello while registration is blocked by this lock;
                    // restoring only the current item would silently lose the rest of the lobby.
                    var restoreNowMs = Environment.TickCount64;
                    for (var remaining = index; remaining < replay.Count; remaining++)
                    {
                        var pending = replay[remaining];
                        DeferredHellos.Store(
                            pending.Scope,
                            pending.SenderClientId,
                            pending.SenderNetId,
                            pending.Payload,
                            restoreNowMs,
                            out _);
                    }
                    return;
                }
                subscriber = _subscriber;
            }

            try
            {
                subscriber.Invoke(hello.SenderClientId, SignalMsgType.Hello, hello.Payload);
                VoiceDiagnostics.Log(
                    "signaling.rpc.deferred-replay",
                    $"sender={hello.SenderClientId} target={scope.LocalClientId} type=Hello ageMs={Math.Max(0, Environment.TickCount64 - hello.ReceivedAtMs)}");
            }
            catch (Exception ex)
            {
                // A transient backend/transport failure must not consume the only bootstrap Hello.
                // The mailbox remains bounded and session-scoped, so retrying it is safe.
                DeferredHellos.Store(
                    hello.Scope,
                    hello.SenderClientId,
                    hello.SenderNetId,
                    hello.Payload,
                    Environment.TickCount64,
                    out _);
                VoiceDiagnostics.Log(
                    "signaling.rpc.error",
                    $"stage=deferred-replay sender={hello.SenderClientId} action=requeued errorType={ex.GetType().Name} error=\"{LogSafe(ex.Message)}\"");
            }
        }
    }

    internal static bool DeferHello(int senderClientId, uint senderNetId, byte[] payload, string reason)
    {
        if (!SignalPayload.TryReadHello(payload, out var version, out var minCompatible, out _)
            || !PeerSessionManager.IsCompatible(version, minCompatible)
            || !TryGetCurrentScope(out var scope))
            return false;

        var stored = DeferredHellos.Store(
            scope,
            senderClientId,
            senderNetId,
            payload,
            Environment.TickCount64,
            out var result);
        VoiceDiagnostics.Log(
            "signaling.rpc.deferred",
            $"sender={senderClientId} target={scope.LocalClientId} type=Hello protocol={version} minCompatible={minCompatible} reason={reason} stored={stored.ToString().ToLowerInvariant()} result={result} pending={DeferredHellos.Count}");
        return stored;
    }

    internal static void ClearDeferredHellos(string reason)
    {
        var count = DeferredHellos.Count;
        DeferredHellos.Clear();
        if (count > 0)
            VoiceDiagnostics.Log("signaling.rpc.deferred-clear", $"reason={LogSafe(reason)} cleared={count}");
    }

    public static bool Send(int targetClientId, SignalMsgType type, byte[] payload)
    {
        if (!VoiceMembership.CanExchangeVoice(targetClientId) || !ValidSize(type, payload.Length)) return false;
        try
        {
            var frame = Frame(type, payload);
            if (!VoiceRpc.Send(targetClientId, VoiceRpcKind.Signal, frame)) return false;
            if (VoiceDiagnostics.IsEnabled)
                VoiceDiagnostics.Log("signaling.rpc.tx",
                    $"target={targetClientId} type={type} payloadBytes={payload.Length} frameBytes={frame.Length} {DescribePayload(type, payload)}");
            return true;
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log("signaling.rpc.send-error",
                $"target={targetClientId} type={type} payloadBytes={payload.Length} errorType={ex.GetType().Name}");
            return false;
        }
    }

    private static bool ValidSize(SignalMsgType type, int length) => type switch
    {
        SignalMsgType.Hello or SignalMsgType.Bye or SignalMsgType.Restart or SignalMsgType.IceRestartRequest => length == 16,
        SignalMsgType.IceMode => length == 17,
        SignalMsgType.Candidate => length is >= 18 and <= VoiceProtocol.MaxCandidatePayloadBytes,
        SignalMsgType.Offer or SignalMsgType.Answer or SignalMsgType.IceRestartOffer =>
            length is > 20 and <= VoiceProtocol.MaxSdpPayloadBytes,
        _ => false
    };

    public static byte[] Frame(SignalMsgType type, byte[] payload)
    {
        if (!ValidSize(type, payload.Length)) throw new ArgumentException("Invalid signal size", nameof(payload));
        byte[] frame;
        if (IsCompressed(type))
        {
            using var output = new MemoryStream();
            output.Position = 3;
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
                gzip.Write(payload, 0, payload.Length);
            frame = output.ToArray();
        }
        else
        {
            frame = new byte[3 + payload.Length];
            payload.CopyTo(frame, 3);
        }
        frame[0] = (byte)type;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1), (ushort)payload.Length);
        return frame;
    }

    public static bool TryParse(byte[] frame, out SignalMsgType type, out byte[] payload)
    {
        type = default;
        payload = Array.Empty<byte>();
        if (frame == null || frame.Length is < 3 or > MaxFrameBytes) return false;
        type = (SignalMsgType)frame[0];
        int length = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(1));
        if (!ValidSize(type, length)) return false;
        if (!IsCompressed(type))
        {
            if (frame.Length != 3 + length) return false;
            payload = frame[3..];
            return true;
        }
        if (frame.Length < 21 || frame[3] != 0x1f || frame[4] != 0x8b || frame[5] != 8 || frame[6] != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(frame.Length - 4)) != length) return false;

        try
        {
            using var input = new MemoryStream(frame, 3, frame.Length - 3, writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            var result = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = gzip.Read(result, offset, length - offset);
                if (read == 0) return false;
                offset += read;
            }
            if (gzip.ReadByte() != -1) return false;
            payload = result;
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool IsCompressed(SignalMsgType type)
        => type is SignalMsgType.Offer or SignalMsgType.Answer or SignalMsgType.IceRestartOffer;

    private static string DescribePayload(SignalMsgType type, byte[]? payload)
    {
        payload ??= Array.Empty<byte>();
        switch (type)
        {
            case SignalMsgType.Hello:
                return SignalPayload.TryReadHello(payload, out var version, out var minCompatible, out var sessionId)
                    ? $"protocol={version} minCompatible={minCompatible} session={sessionId}"
                    : "metadata=unparseable";
            case SignalMsgType.Offer:
            case SignalMsgType.Answer:
            case SignalMsgType.IceRestartOffer:
                return SignalPayload.TryReadScopedSdp(payload, out _, out var negotiationId, out var sdpType, out var sdp)
                    ? $"negotiation={negotiationId} sdpType={LogSafe(sdpType)} sdpBytes={Encoding.UTF8.GetByteCount(sdp)}"
                    : "metadata=unparseable";
            case SignalMsgType.Candidate:
                return SignalPayload.TryReadScopedCandidate(payload, out _, out var candidateNegotiationId, out var candidate)
                    ? $"negotiation={candidateNegotiationId} candidateBytes={Encoding.UTF8.GetByteCount(candidate)}"
                    : "metadata=unparseable";
            case SignalMsgType.IceMode:
                if (SignalPayload.TryReadIceMode(payload, out var iceSession, out var iceNegotiation, out var scopedRelayOnly))
                    return $"session={iceSession} negotiation={iceNegotiation} relayOnly={scopedRelayOnly.ToString().ToLowerInvariant()}";
                return "metadata=unparseable";
            case SignalMsgType.Bye:
            case SignalMsgType.Restart:
            case SignalMsgType.IceRestartRequest:
                if (SignalPayload.TryReadControl(payload, out var controlSession, out var controlNegotiation))
                    return $"session={controlSession} negotiation={controlNegotiation}";
                return "metadata=unexpected-payload";
            default:
                return "metadata=unknown-type";
        }
    }

    private static string LogSafe(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "none";
        var sanitized = value.Replace('\\', '/').Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ');
        return sanitized.Length <= 160 ? sanitized : sanitized.Substring(0, 160);
    }

    private static long NextSubscriberGenerationLocked()
    {
        if (_subscriberGeneration == long.MaxValue) _subscriberGeneration = 0;
        return ++_subscriberGeneration;
    }

    private static bool TryGetCurrentScope(out SignalingSessionScope scope)
    {
        scope = default;
        try
        {
            var client = AmongUsClient.Instance;
            if (client == null) return false;
            scope = new SignalingSessionScope(client.GameId, client.ClientId);
            return scope.IsValid;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsCurrentRosterClient(int clientId)
    {
        if (clientId < 0 || !VoiceMembership.CanExchangeVoice(clientId)) return false;
        try
        {
            var client = AmongUsClient.Instance;
            if (client == null) return false;
            foreach (var remote in client.allClients)
                if (remote != null && remote.Id == clientId)
                    return true;
        }
        catch
        {
        }
        return false;
    }

    internal static void RemoveDeferredHello(int senderClientId, string reason)
    {
        if (!TryGetCurrentScope(out var scope)) return;
        if (DeferredHellos.Remove(scope, senderClientId))
            VoiceDiagnostics.Log(
                "signaling.rpc.deferred-remove",
                $"sender={senderClientId} target={scope.LocalClientId} reason={reason} pending={DeferredHellos.Count}");
    }

    internal static void Receive(PlayerControl player, int senderClientId, SignalMsgType type, byte[] payload)
    {
        if (VoiceDiagnostics.IsEnabled)
            VoiceDiagnostics.Log("signaling.rpc.rx",
                $"sender={senderClientId} type={type} payloadBytes={payload.Length} {DescribePayload(type, payload)}");

        if (type == SignalMsgType.Hello) RemoveDeferredHello(senderClientId, "hello-received");
        else if (type == SignalMsgType.Bye) RemoveDeferredHello(senderClientId, "bye-received");
        Action<int, SignalMsgType, byte[]>? handler;
        lock (SubscriberSync) handler = _subscriber;
        if (handler != null) handler.Invoke(senderClientId, type, payload);
        else if (type == SignalMsgType.Hello) DeferHello(senderClientId, player.NetId, payload, "no-subscriber");
    }
}
