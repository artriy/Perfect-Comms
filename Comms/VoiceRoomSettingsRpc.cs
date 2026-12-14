using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Hazel;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceRoomSettingsRpc
{
    private const byte RpcId = 203;
    internal const byte LegacySnapshotKind = 1;
    private const byte RequestKind = 4;
    internal const byte SnapshotKind = 5;
    internal const byte SnapshotSchema = 5;
    private const int MaxSyncedModOptions = 256;

    // Each schema is a self-contained, exact binary layout. The old kind-1 envelope had no
    // schema marker and was extended in-place repeatedly; its remaining-byte heuristics can
    // misread later fields at earlier offsets, so it must never enter the current decoder.
    private const int SnapshotHeaderBytes = 3; // schema:byte + bodyLength:ushort
    private const int FixedSettingsBytes = 40;
    private const int ModOptionBytes = 9; // keyHash:int + isEnum:byte + value:int
    private const int MaxBackendServerUrlBytes = 512;
    internal const int MaxSnapshotPayloadBytes = SnapshotHeaderBytes + FixedSettingsBytes + 2
        + MaxBackendServerUrlBytes + 2 + MaxSyncedModOptions * ModOptionBytes;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal readonly record struct SyncedModOptionValue(int Hash, bool IsEnum, int Value);

    public static bool TrySendSnapshot(VoiceRoomSettingsSnapshot settings, int targetClientId)
    {
        var client = AmongUsClient.Instance;
        var roster = VoiceMembership.Roster;
        if (client == null || !client.AmHost || roster.HostId != client.ClientId ||
            (targetClientId >= 0 && !roster.Includes(targetClientId))) return false;
        if (roster.Installed.Count == 1 && targetClientId < 0) return true;
        try
        {
            var seats = roster.Encode(client.GameId);
            var rules = EncodeSnapshotPayload(settings, CollectModOptions());
            bool sent = true;
            foreach (var id in roster.Installed)
            {
                if (id == client.ClientId || (targetClientId >= 0 && id != targetClientId)) continue;
                if (!TryStartWriter(id, "snapshot", out var writer))
                {
                    sent = false;
                    continue;
                }
                writer.Write(SnapshotKind);
                writer.Write((byte)seats.Length);
                writer.Write((byte)(seats.Length >> 8));
                writer.Write(seats);
                writer.Write(rules);
                sent &= TryFinishWriter(writer, id, "snapshot");
            }
            return sent;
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
        if (targetClientId < 0 || !VoiceMembership.CanRequest ||
            !TryStartWriter(targetClientId, "request", out var writer)) return false;
        try
        {
            var intent = VoiceMembership.Intent;
            writer.Write(RequestKind);
            writer.Write(AmongUsClient.Instance.GameId);
            writer.Write(targetClientId);
            writer.Write(intent.Sequence);
            writer.Write(intent.Joined);
            writer.Write(VoiceChatPluginMain.Version);
            return TryFinishWriter(writer, targetClientId, "request");
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log(
                "settings.rpc.send_failed",
                $"op=request target={targetClientId} errorType={ex.GetType().Name} error=\"{Safe(ex.Message)}\"");
            return false;
        }
    }

    private static bool TryStartWriter(int targetClientId, string operation, out MessageWriter writer)
    {
        writer = null!;
        if (targetClientId < 0)
        {
            VoiceDiagnostics.Log("settings.rpc.send_deferred", $"op={operation} target={targetClientId} reason=invalid-target");
            return false;
        }

        var client = AmongUsClient.Instance;
        if (client == null)
        {
            VoiceDiagnostics.Log("settings.rpc.send_deferred", $"op={operation} target={targetClientId} reason=client-unavailable");
            return false;
        }

        var localPlayer = PlayerControl.LocalPlayer;
        if (localPlayer == null)
        {
            VoiceDiagnostics.Log("settings.rpc.send_deferred", $"op={operation} target={targetClientId} reason=local-player-unavailable");
            return false;
        }

        try
        {
            writer = client.StartRpcImmediately(
                localPlayer.NetId,
                RpcId,
                SendOption.Reliable,
                targetClientId);
            return writer != null;
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log(
                "settings.rpc.send_failed",
                $"op={operation} target={targetClientId} stage=start errorType={ex.GetType().Name} error=\"{Safe(ex.Message)}\"");
            return false;
        }
    }

    private static bool TryFinishWriter(MessageWriter writer, int targetClientId, string operation)
    {
        try
        {
            var client = AmongUsClient.Instance;
            if (client == null)
            {
                VoiceDiagnostics.Log("settings.rpc.send_deferred", $"op={operation} target={targetClientId} reason=client-lost-before-finish");
                return false;
            }
            client.FinishRpcImmediately(writer);
            return true;
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.Log(
                "settings.rpc.send_failed",
                $"op={operation} target={targetClientId} stage=finish errorType={ex.GetType().Name} error=\"{Safe(ex.Message)}\"");
            return false;
        }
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
        IReadOnlyList<SyncedModOptionValue> modOptions)
    {
        if (modOptions == null) throw new ArgumentNullException(nameof(modOptions));
        if (modOptions.Count > MaxSyncedModOptions)
            throw new ArgumentOutOfRangeException(nameof(modOptions), $"at most {MaxSyncedModOptions} values are allowed");

        settings = NormalizeForWire(settings);
        var serverUrlBytes = StrictUtf8.GetBytes(settings.BackendServerUrl ?? string.Empty);
        if (serverUrlBytes.Length > MaxBackendServerUrlBytes)
            throw new ArgumentOutOfRangeException(nameof(settings), $"backend URL exceeds {MaxBackendServerUrlBytes} UTF-8 bytes");

        int payloadLength = SnapshotHeaderBytes + FixedSettingsBytes + 2 + serverUrlBytes.Length
            + 2 + modOptions.Count * ModOptionBytes;
        var payload = new byte[payloadLength];
        payload[0] = SnapshotSchema;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1), checked((ushort)(payloadLength - SnapshotHeaderBytes)));

        int offset = SnapshotHeaderBytes;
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

        if (offset != SnapshotHeaderBytes + FixedSettingsBytes)
            throw new InvalidOperationException("settings schema size invariant failed");

        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset), checked((ushort)serverUrlBytes.Length));
        offset += 2;
        serverUrlBytes.CopyTo(payload.AsSpan(offset));
        offset += serverUrlBytes.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset), checked((ushort)modOptions.Count));
        offset += 2;

        for (int i = 0; i < modOptions.Count; i++)
        {
            var value = modOptions[i];
            WriteInt32(payload, ref offset, value.Hash);
            WriteBoolean(payload, ref offset, value.IsEnum);
            WriteInt32(payload, ref offset, value.Value);
        }

        if (offset != payload.Length)
            throw new InvalidOperationException("snapshot payload size invariant failed");
        return payload;
    }

    internal static bool TryDecodeSnapshotPayload(
        byte kind,
        ReadOnlySpan<byte> payload,
        out VoiceRoomSettingsSnapshot settings,
        out List<SyncedModOptionValue> modOptions,
        out string reason)
    {
        settings = default;
        modOptions = new List<SyncedModOptionValue>();
        reason = string.Empty;

        if (kind == LegacySnapshotKind)
        {
            reason = "legacy-unversioned";
            return false;
        }
        if (kind != SnapshotKind)
        {
            reason = "unknown-kind";
            return false;
        }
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

        int offset = SnapshotHeaderBytes;
        int backend = ReadInt32(payload, ref offset);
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

        string backendServerUrl;
        try
        {
            backendServerUrl = StrictUtf8.GetString(payload.Slice(offset, serverUrlLength));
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

        var parsedOptions = new List<SyncedModOptionValue>(modOptionCount);
        for (int i = 0; i < modOptionCount; i++)
        {
            int hash = ReadInt32(payload, ref offset);
            if (!TryReadBoolean(payload, ref offset, out bool isEnum))
            {
                reason = "invalid-mod-option-kind";
                return false;
            }
            int value = ReadInt32(payload, ref offset);
            parsedOptions.Add(new SyncedModOptionValue(hash, isEnum, value));
        }
        if (offset != payload.Length)
        {
            reason = "trailing-data";
            return false;
        }

        settings = new VoiceRoomSettingsSnapshot(
            backend,
            backendServerUrl,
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
            ghostsHearLivingDuringTasks).Clamp();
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

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc))]
    private static class PlayerControlHandleRpcPatch
    {
        public static void Postfix(PlayerControl __instance, byte callId, MessageReader reader)
        {
            if (callId != RpcId) return;

            try
            {
                var kind = reader.ReadByte();
                if (kind == SnapshotKind || kind == LegacySnapshotKind)
                {
                    if (AmongUsClient.Instance?.AmHost == true) return;
                    if (!VoiceHostAuthority.IsTrustedHostSender(__instance,
                            VoiceChatRoom.Current?.CurrentSnapshot,
                            "rpc",
                            out var sender,
                            out var authReason,
                            out var hostClientId,
                            out var hostPlayerId))
                    {
                        VoiceDiagnostics.Log("settings.snapshot.rejected",
                            $"{sender.ToDiagnosticFields()} reason={authReason} hostClient={hostClientId} hostPlayer={hostPlayerId}");
                        // Stale host id (e.g. post-migration): re-request a fresh snapshot.
                        VoiceChatRoom.NoteHostSettingsSnapshotRejected(trustedSender: false);
                        return;
                    }

                    // The unversioned kind-1 payload was extended in-place across many releases.
                    // It is impossible to distinguish all of those layouts safely, so a legacy
                    // sender matched to the host object is asked for a compatible snapshot instead
                    // of applying shifted settings. A host-object match is compatibility validation
                    // rather than hostile-client authentication. Current payloads are bounded before
                    // allocating their byte buffer.
                    if (kind == LegacySnapshotKind || reader.BytesRemaining < 2 ||
                        reader.BytesRemaining > 2 + VoiceRoster.MaxBytes + MaxSnapshotPayloadBytes)
                    {
                        string wireReason = kind == LegacySnapshotKind ? "legacy-unversioned" : "payload-oversized";
                        VoiceDiagnostics.Log("settings.snapshot.rejected",
                            $"{sender.ToDiagnosticFields()} reason={wireReason} kind={kind} hostClient={hostClientId} hostPlayer={hostPlayerId}");
                        VoiceChatRoom.NoteHostSettingsSnapshotRejected(trustedSender: true);
                        return;
                    }

                    int rosterBytes = reader.ReadByte() | (reader.ReadByte() << 8);
                    if (rosterBytes > VoiceRoster.MaxBytes || rosterBytes > reader.BytesRemaining ||
                        reader.BytesRemaining - rosterBytes > MaxSnapshotPayloadBytes) return;
                    var roster = reader.ReadBytes(rosterBytes);
                    var payload = reader.ReadBytes(reader.BytesRemaining);
                    if (!TryDecodeSnapshotPayload(kind, payload, out var settings, out var modOptions, out var decodeReason))
                    {
                        VoiceDiagnostics.Log("settings.snapshot.rejected",
                            $"{sender.ToDiagnosticFields()} reason={decodeReason} kind={kind} hostClient={hostClientId} hostPlayer={hostPlayerId}");
                        VoiceChatRoom.NoteHostSettingsSnapshotRejected(trustedSender: true);
                        return;
                    }

                    // Everything is still inert here. Mutate host-synced state only after both
                    // the host-object compatibility check and complete, exact schema validation succeed.
                    if (!VoiceMembership.ReceiveRoster(roster, hostClientId)) return;
                    VoiceRoomSettingsState.ApplyRemote(settings, AmongUsClient.Instance?.GameId ?? 0);
                    VoiceModRegistry.BeginRemoteSync();
                    ApplyDecodedModOptions(trusted: true, modOptions, VoiceModRegistry.ApplySyncedValue);
                    VoiceChatRoom.NoteHostSettingsSnapshotApplied("rpc", hostClientId, hostPlayerId);
                    VoiceDiagnostics.Log("settings.snapshot.applied",
                        $"{sender.ToDiagnosticFields()} kind=host-snapshot schema={SnapshotSchema} hostClient={hostClientId} hostPlayer={hostPlayerId}");
                    return;
                }

                var client = AmongUsClient.Instance;
                if (kind != RequestKind || client == null || !client.AmHost || reader.BytesRemaining != 14 + VoiceChatPluginMain.Version.Length ||
                    reader.ReadInt32() != client.GameId || reader.ReadInt32() != client.ClientId) return;
                var sequence = reader.ReadInt32();
                var joined = reader.ReadByte();
                if (sequence < 1 || joined > 1 || reader.ReadByte() != VoiceChatPluginMain.Version.Length) return;
                foreach (char c in VoiceChatPluginMain.Version)
                    if (reader.ReadByte() != c) return;
                var guest = VoiceHostAuthority.FromPlayer(__instance, "rpc");
                if (VoiceMembership.ReceiveIntent(guest.SenderClientId, new VoiceSeat(sequence, joined == 1)))
                    VoiceChatRoom.RespondToHostSettingsRequest(guest);
            }
            catch (Exception ex)
            {
                VoiceDiagnostics.Log("settings.rpc.error", $"error=\"{ex.Message}\"");
            }
        }
    }
}
