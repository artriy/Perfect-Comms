using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceRoomSettingsRpc
{
    internal const byte SnapshotSchema = 5;
    private const int MaxSyncedModOptions = 256;
    private const int SnapshotHeaderBytes = 3;
    private const int FixedSettingsBytes = 40;
    private const int ModOptionBytes = 9;
    private const int MaxBackendServerUrlBytes = 512;
    internal const int MaxSnapshotPayloadBytes = SnapshotHeaderBytes + FixedSettingsBytes + 2
        + MaxBackendServerUrlBytes + 2 + MaxSyncedModOptions * ModOptionBytes;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly byte[] CurrentVersion = StrictUtf8.GetBytes(VoiceChatPluginMain.Version);

    internal readonly record struct SyncedModOptionValue(int Hash, bool IsEnum, int Value);

    public static bool TrySendSnapshot(VoiceRoomSettingsSnapshot settings, int targetClientId, bool pendingOnly,
        Guid reply = default)
    {
        var client = AmongUsClient.Instance;
        var roster = VoiceMembership.Roster;
        if (client == null || !client.AmHost || roster.HostId != client.ClientId ||
            targetClientId == client.ClientId || (targetClientId >= 0 && !roster.Includes(targetClientId))) return false;
        try
        {
            if (reply != Guid.Empty && (targetClientId < 0 || VoiceJoinGuard.Mode != VoiceNetworkMode.Registered)) return false;
            var payload = roster.Installed.Count == 1 ? Array.Empty<byte>() :
                EncodeSnapshot(roster.Encode(client.GameId), settings, CollectModOptions(), reply);
            if (targetClientId >= 0)
            {
                if (!VoiceRpc.Send(targetClientId, VoiceRpcKind.SettingsSnapshot, payload)) return false;
                roster.NoteTargetedSnapshot(targetClientId, payload.AsSpan(reply == Guid.Empty ? 0 : VoiceOfficialGuest.HeaderBytes));
                return true;
            }

            return roster.DeliverSnapshot(payload, pendingOnly,
                static (id, body) => VoiceRpc.Send(id, VoiceRpcKind.SettingsSnapshot, body));
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log(
                "settings.rpc.send_failed",
                $"op=snapshot target={targetClientId} errorType={ex.GetType().Name} error=\"{Safe(ex.Message)}\"");
            return false;
        }
    }

    public static bool TrySendRequest(int targetClientId)
    {
        var client = AmongUsClient.Instance;
        return client != null && targetClientId >= 0 && VoiceMembership.CanRequest &&
            VoiceRpc.Send(targetClientId, VoiceRpcKind.SettingsRequest, EncodeRequestPayload(client.GameId, targetClientId));
    }

    internal static byte[] EncodeRequestPayload(int gameId, int targetClientId, Guid requestId = default)
    {
        int prefix = requestId == Guid.Empty ? 0 : VoiceOfficialGuest.HeaderBytes;
        var payload = new byte[prefix + 9 + CurrentVersion.Length];
        if (prefix != 0) VoiceOfficialGuest.WriteHeader(payload, requestId);
        var body = payload.AsSpan(prefix);
        BinaryPrimitives.WriteInt32LittleEndian(body, gameId);
        BinaryPrimitives.WriteInt32LittleEndian(body[4..], targetClientId);
        body[8] = checked((byte)CurrentVersion.Length);
        CurrentVersion.CopyTo(body[9..]);
        return payload;
    }

    internal static bool MatchesRequest(ReadOnlySpan<byte> payload, int gameId, int targetClientId)
        => gameId != 0 && targetClientId >= 0 && payload.Length == 9 + CurrentVersion.Length &&
           BinaryPrimitives.ReadInt32LittleEndian(payload) == gameId &&
           BinaryPrimitives.ReadInt32LittleEndian(payload[4..]) == targetClientId &&
           payload[8] == CurrentVersion.Length && payload[9..].SequenceEqual(CurrentVersion);

    internal static byte[] EncodeSnapshot(
        ReadOnlySpan<byte> roster, VoiceRoomSettingsSnapshot settings, IReadOnlyList<SyncedModOptionValue> modOptions,
        Guid reply = default)
    {
        if (roster.IsEmpty || roster.Length > VoiceRoster.MaxBytes)
            throw new ArgumentOutOfRangeException(nameof(roster));

        int prefix = reply == Guid.Empty ? 0 : VoiceOfficialGuest.HeaderBytes;
        var payload = EncodeSnapshotPayload(settings, modOptions, prefixBytes: prefix + 3 + CurrentVersion.Length + roster.Length);
        if (prefix != 0) VoiceOfficialGuest.WriteHeader(payload, reply);
        var body = payload.AsSpan(prefix);
        BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)roster.Length);
        body[2] = checked((byte)CurrentVersion.Length);
        CurrentVersion.CopyTo(body[3..]);
        roster.CopyTo(body[(3 + CurrentVersion.Length)..]);
        return payload;
    }

    internal static bool TryDecodeSnapshotEnvelope(
        ReadOnlySpan<byte> payload,
        out ReadOnlySpan<byte> roster,
        out VoiceRoomSettingsSnapshot settings,
        out SyncedModOptionValue[] modOptions,
        out string reason)
    {
        roster = default;
        int size = payload.Length < 2 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(payload);
        int start = 3 + CurrentVersion.Length;
        if (size == 0 || size > VoiceRoster.MaxBytes || size > payload.Length - start ||
            payload[2] != CurrentVersion.Length || !payload.Slice(3, CurrentVersion.Length).SequenceEqual(CurrentVersion))
        {
            settings = default;
            modOptions = Array.Empty<SyncedModOptionValue>();
            reason = "invalid-roster-or-version";
            return false;
        }
        if (!TryDecodeSnapshotPayload(payload[(start + size)..], out settings, out modOptions, out reason))
            return false;
        roster = payload.Slice(start, size);
        return true;
    }

    private static string Safe(string? value)
        => (value ?? string.Empty).Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ');

    private static List<SyncedModOptionValue> CollectModOptions()
    {
        var result = new List<SyncedModOptionValue>();
        foreach (var entry in VoiceModRegistry.SyncedValues())
        {
            if (result.Count >= MaxSyncedModOptions)
                throw new InvalidOperationException($"too many synced mod options (max={MaxSyncedModOptions})");
            result.Add(new SyncedModOptionValue(entry.Hash, entry.IsEnum, entry.Value));
        }
        return result;
    }

    internal static byte[] EncodeSnapshotPayload(
        VoiceRoomSettingsSnapshot settings,
        IReadOnlyList<SyncedModOptionValue> modOptions,
        int prefixBytes = 0)
    {
        if (modOptions == null) throw new ArgumentNullException(nameof(modOptions));
        if (modOptions.Count > MaxSyncedModOptions)
            throw new ArgumentOutOfRangeException(nameof(modOptions), $"at most {MaxSyncedModOptions} values are allowed");

        settings = NormalizeForWire(settings);
        int bodyLength = FixedSettingsBytes + 4 + modOptions.Count * ModOptionBytes;
        var payload = new byte[prefixBytes + SnapshotHeaderBytes + bodyLength];
        payload[prefixBytes] = SnapshotSchema;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(prefixBytes + 1), checked((ushort)bodyLength));

        int offset = prefixBytes + SnapshotHeaderBytes;
        WriteInt32(payload, ref offset, settings.Backend);
        WriteSingle(payload, ref offset, settings.MaxChatDistance);
        WriteInt32(payload, ref offset, settings.FalloffMode);
        WriteInt32(payload, ref offset, settings.OcclusionMode);
        WriteBoolean(payload, ref offset, settings.WallsBlockSound);
        WriteBoolean(payload, ref offset, settings.OnlyHearInSight);
        WriteBoolean(payload, ref offset, settings.ImpostorHearGhosts);
        WriteBoolean(payload, ref offset, settings.HearInVent);
        WriteBoolean(payload, ref offset, settings.VentPrivateChat);
        WriteBoolean(payload, ref offset, settings.CommsSabDisables);
        WriteBoolean(payload, ref offset, settings.CameraCanHear);
        WriteBoolean(payload, ref offset, settings.TeamRadio);
        WriteBoolean(payload, ref offset, settings.TeamRadioImpostors);
        WriteBoolean(payload, ref offset, settings.OnlyGhostsCanTalk);
        WriteBoolean(payload, ref offset, settings.OnlyMeetingOrLobby);
        WriteBoolean(payload, ref offset, settings.OnlyMeetingOrLobbyAffectsGhosts);
        WriteBoolean(payload, ref offset, settings.TeamRadioInMeetings);
        WriteBoolean(payload, ref offset, settings.TeamRadioInTasks);
        WriteBoolean(payload, ref offset, settings.GhostsHearEachOtherUnlimited);
        WriteBoolean(payload, ref offset, settings.GracePeriodEnabled);
        WriteBoolean(payload, ref offset, settings.MeetingOnlyImpostorChat);
        WriteBoolean(payload, ref offset, settings.ImpostorsTalkAcrossDeath);
        WriteBoolean(payload, ref offset, settings.ImpostorsTalkAcrossDeathInMeetings);
        WriteBoolean(payload, ref offset, settings.GhostsHearLivingDuringTasks);
        WriteSingle(payload, ref offset, settings.GracePeriodSeconds);

        if (offset != prefixBytes + SnapshotHeaderBytes + FixedSettingsBytes)
            throw new InvalidOperationException("settings schema size invariant failed");

        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset), 0);
        offset += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset), checked((ushort)modOptions.Count));
        offset += 2;

        for (int i = 0; i < modOptions.Count; i++)
        {
            var value = modOptions[i];
            if (!value.IsEnum && value.Value is not (0 or 1))
                throw new ArgumentOutOfRangeException(nameof(modOptions), "invalid boolean mod option");
            WriteInt32(payload, ref offset, value.Hash);
            WriteBoolean(payload, ref offset, value.IsEnum);
            WriteInt32(payload, ref offset, value.Value);
        }

        if (offset != payload.Length)
            throw new InvalidOperationException("snapshot payload size invariant failed");
        return payload;
    }

    internal static bool TryDecodeSnapshotPayload(
        ReadOnlySpan<byte> payload,
        out VoiceRoomSettingsSnapshot settings,
        out SyncedModOptionValue[] modOptions,
        out string reason)
    {
        settings = default;
        modOptions = Array.Empty<SyncedModOptionValue>();
        reason = string.Empty;
        if (payload.Length > MaxSnapshotPayloadBytes)
        {
            reason = "payload-oversized";
            return false;
        }
        if (payload.Length < SnapshotHeaderBytes)
        {
            reason = "header-truncated";
            return false;
        }
        if (payload[0] != SnapshotSchema)
        {
            reason = "unsupported-schema";
            return false;
        }
        int declaredBodyLength = BinaryPrimitives.ReadUInt16LittleEndian(payload[1..]);
        if (declaredBodyLength != payload.Length - SnapshotHeaderBytes)
        {
            reason = "body-length-mismatch";
            return false;
        }
        if (payload.Length < SnapshotHeaderBytes + FixedSettingsBytes + 4)
        {
            reason = "settings-truncated";
            return false;
        }

        int offset = SnapshotHeaderBytes + sizeof(int);
        float maxChatDistance = ReadSingle(payload, ref offset);
        int falloffMode = ReadInt32(payload, ref offset);
        int occlusionMode = ReadInt32(payload, ref offset);
        if (!TryReadBoolean(payload, ref offset, out bool wallsBlockSound)
            || !TryReadBoolean(payload, ref offset, out bool onlyHearInSight)
            || !TryReadBoolean(payload, ref offset, out bool impostorHearGhosts)
            || !TryReadBoolean(payload, ref offset, out bool hearInVent)
            || !TryReadBoolean(payload, ref offset, out bool ventPrivateChat)
            || !TryReadBoolean(payload, ref offset, out bool commsSabDisables)
            || !TryReadBoolean(payload, ref offset, out bool cameraCanHear)
            || !TryReadBoolean(payload, ref offset, out bool teamRadio)
            || !TryReadBoolean(payload, ref offset, out bool teamRadioImpostors)
            || !TryReadBoolean(payload, ref offset, out bool onlyGhostsCanTalk)
            || !TryReadBoolean(payload, ref offset, out bool onlyMeetingOrLobby)
            || !TryReadBoolean(payload, ref offset, out bool onlyMeetingOrLobbyAffectsGhosts)
            || !TryReadBoolean(payload, ref offset, out bool teamRadioInMeetings)
            || !TryReadBoolean(payload, ref offset, out bool teamRadioInTasks)
            || !TryReadBoolean(payload, ref offset, out bool ghostsHearEachOtherUnlimited)
            || !TryReadBoolean(payload, ref offset, out bool gracePeriodEnabled)
            || !TryReadBoolean(payload, ref offset, out bool meetingOnlyImpostorChat)
            || !TryReadBoolean(payload, ref offset, out bool impostorsTalkAcrossDeath)
            || !TryReadBoolean(payload, ref offset, out bool impostorsTalkAcrossDeathInMeetings)
            || !TryReadBoolean(payload, ref offset, out bool ghostsHearLivingDuringTasks))
        {
            reason = "invalid-boolean";
            return false;
        }
        float gracePeriodSeconds = ReadSingle(payload, ref offset);
        if (!float.IsFinite(maxChatDistance) || !float.IsFinite(gracePeriodSeconds))
        {
            reason = "non-finite-number";
            return false;
        }
        if (offset != SnapshotHeaderBytes + FixedSettingsBytes)
        {
            reason = "settings-size-mismatch";
            return false;
        }

        int serverUrlLength = BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);
        offset += 2;
        if (serverUrlLength > MaxBackendServerUrlBytes || payload.Length - offset < serverUrlLength + 2)
        {
            reason = "invalid-backend-url-length";
            return false;
        }

        try
        {
            StrictUtf8.GetCharCount(payload.Slice(offset, serverUrlLength));
        }
        catch (DecoderFallbackException)
        {
            reason = "invalid-backend-url-utf8";
            return false;
        }
        offset += serverUrlLength;

        int modOptionCount = BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);
        offset += 2;
        if (modOptionCount > MaxSyncedModOptions
            || payload.Length - offset != modOptionCount * ModOptionBytes)
        {
            reason = "invalid-mod-option-block";
            return false;
        }

        var parsedOptions = modOptionCount == 0 ? Array.Empty<SyncedModOptionValue>() : new SyncedModOptionValue[modOptionCount];
        for (int i = 0; i < modOptionCount; i++)
        {
            int hash = ReadInt32(payload, ref offset);
            if (!TryReadBoolean(payload, ref offset, out bool isEnum))
            {
                reason = "invalid-mod-option-kind";
                return false;
            }
            int value = ReadInt32(payload, ref offset);
            if (!isEnum && value is not (0 or 1))
            {
                reason = "invalid-mod-option-boolean";
                return false;
            }
            parsedOptions[i] = new SyncedModOptionValue(hash, isEnum, value);
        }

        var decoded = new VoiceRoomSettingsSnapshot(
            VoiceRoomSettingsSnapshot.ReservedBackend,
            VoiceRoomSettingsSnapshot.ReservedBackendServerUrl,
            maxChatDistance,
            falloffMode,
            occlusionMode,
            wallsBlockSound,
            onlyHearInSight,
            impostorHearGhosts,
            hearInVent,
            ventPrivateChat,
            commsSabDisables,
            cameraCanHear,
            teamRadio,
            teamRadioImpostors,
            onlyGhostsCanTalk,
            onlyMeetingOrLobby,
            onlyMeetingOrLobbyAffectsGhosts,
            teamRadioInMeetings,
            teamRadioInTasks,
            ghostsHearEachOtherUnlimited,
            gracePeriodEnabled,
            gracePeriodSeconds,
            meetingOnlyImpostorChat,
            impostorsTalkAcrossDeath,
            impostorsTalkAcrossDeathInMeetings,
            ghostsHearLivingDuringTasks);
        if (decoded != decoded.Clamp())
        {
            reason = "invalid-setting";
            return false;
        }
        settings = decoded;
        modOptions = parsedOptions;
        return true;
    }

    internal static bool ApplyDecodedModOptions(
        bool trusted,
        System.Collections.Generic.IReadOnlyList<SyncedModOptionValue> values,
        System.Action<int, bool, int> apply)
    {
        if (!trusted) return false;
        for (int i = 0; i < values.Count; i++)
        {
            var value = values[i];
            apply(value.Hash, value.IsEnum, value.Value);
        }
        return true;
    }

    private static VoiceRoomSettingsSnapshot NormalizeForWire(VoiceRoomSettingsSnapshot settings)
    {
        var normalized = settings.Clamp();
        var defaults = VoiceRoomSettingsSnapshot.Defaults;
        if (!float.IsFinite(normalized.MaxChatDistance))
            normalized = normalized with { MaxChatDistance = defaults.MaxChatDistance };
        if (!float.IsFinite(normalized.GracePeriodSeconds))
            normalized = normalized with { GracePeriodSeconds = defaults.GracePeriodSeconds };
        return normalized;
    }

    private static void WriteInt32(byte[] buffer, ref int offset, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset), value);
        offset += 4;
    }

    private static int ReadInt32(ReadOnlySpan<byte> buffer, ref int offset)
    {
        int value = BinaryPrimitives.ReadInt32LittleEndian(buffer[offset..]);
        offset += 4;
        return value;
    }

    private static void WriteSingle(byte[] buffer, ref int offset, float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(offset), value);
        offset += 4;
    }

    private static float ReadSingle(ReadOnlySpan<byte> buffer, ref int offset)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(buffer[offset..]);
        offset += 4;
        return value;
    }

    private static void WriteBoolean(byte[] buffer, ref int offset, bool value)
        => buffer[offset++] = value ? (byte)1 : (byte)0;

    private static bool TryReadBoolean(ReadOnlySpan<byte> buffer, ref int offset, out bool value)
    {
        byte raw = buffer[offset++];
        value = raw != 0;
        return raw <= 1;
    }

    internal static void Receive(PlayerControl player, VoiceRpcKind kind, byte[] payload)
    {
        var client = AmongUsClient.Instance;
        if (client == null || !VoiceOfficialGuest.TryReadHeader(payload, VoiceJoinGuard.Mode, out var requestId, out var body)) return;
        if (kind == VoiceRpcKind.SettingsRequest)
        {
            if (!client.AmHost || !MatchesRequest(body, client.GameId, client.ClientId)) return;
            var guest = VoiceHostAuthority.FromPlayer(player, "rpc");
            if (VoiceMembership.ConfirmRequester(guest.SenderClientId))
                VoiceChatRoom.RespondToHostSettingsRequest(guest, requestId);
            return;
        }

        if (kind != VoiceRpcKind.SettingsSnapshot || client.AmHost) return;
        if (!VoiceHostAuthority.IsTrustedHostSender(player, VoiceChatRoom.Current?.CurrentSnapshot, "rpc",
                out var sender, out var authReason, out var hostClientId, out var hostPlayerId))
        {
            VoiceDiagnostics.Log("settings.snapshot.rejected",
                $"{sender.ToDiagnosticFields()} reason={authReason} hostClient={hostClientId} hostPlayer={hostPlayerId}");
            VoiceChatRoom.NoteHostSettingsSnapshotRejected(trustedSender: false);
            return;
        }
        if (!TryDecodeSnapshotEnvelope(body, out var roster, out var settings, out var modOptions, out var reason))
        {
            VoiceDiagnostics.Log("settings.snapshot.rejected",
                $"{sender.ToDiagnosticFields()} reason={reason} hostClient={hostClientId} hostPlayer={hostPlayerId}");
            VoiceChatRoom.NoteHostSettingsSnapshotRejected(trustedSender: true);
            return;
        }

        if (!VoiceMembership.ReceiveRoster(roster, hostClientId, requestId)) return;
        VoiceRoomSettingsState.ApplyRemote(settings, client.GameId);
        VoiceModRegistry.BeginRemoteSync();
        ApplyDecodedModOptions(trusted: true, modOptions, VoiceModRegistry.ApplySyncedValue);
        VoiceChatRoom.NoteHostSettingsSnapshotApplied("rpc", hostClientId, hostPlayerId);
        VoiceDiagnostics.Log("settings.snapshot.applied",
            $"{sender.ToDiagnosticFields()} kind=host-snapshot schema={SnapshotSchema} hostClient={hostClientId} hostPlayer={hostPlayerId}");
    }
}
