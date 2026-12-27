using System;
using System.Buffers.Binary;
using System.Text;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceRadioStateRpc
{
    private const int HeaderBytes = 4;
    private const int KeyOffset = HeaderBytes + sizeof(ushort);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static bool TrySend(byte playerId, VoiceRadioState state, int targetClientId, VoiceGamePhase phase)
        => targetClientId >= 0 && TryEncodePayload(playerId, state, phase, out var payload) &&
           VoiceRpc.Send(targetClientId, VoiceRpcKind.Radio, payload);

    internal static void Receive(PlayerControl player, byte[] payload)
    {
        byte playerId = player.PlayerId;
        if (!TryDecodePayload(payload, playerId, out var state, out var phase) ||
            !VoiceMembership.CanExchangeVoice(VoiceHostAuthority.FromPlayer(player, "rpc").SenderClientId)) return;
        VoiceChatRoom.ApplyRemoteRadioState(playerId, state, phase);
    }

    private static bool IsValidPhase(bool active, VoiceGamePhase phase)
        => active
            ? VoiceSceneState.IsTaskVoicePhase(phase) || VoiceSceneState.IsMeetingVoicePhase(phase)
            : (uint)phase <= (uint)VoiceGamePhase.EndGame;

    internal static bool TryEncodePayload(byte playerId, VoiceRadioState state, VoiceGamePhase phase, out byte[] payload)
    {
        payload = Array.Empty<byte>();
        bool active = state.Channel != VoiceTeamRadioChannel.None;
        if (playerId == byte.MaxValue || !IsValidPhase(active, phase) ||
            state.Channel != VoiceTeamRadioChannels.Normalize(state.Channel)) return false;

        int size = HeaderBytes;
        if (state.Channel == VoiceTeamRadioChannel.External)
        {
            if (!VoiceManagedRadioWireKey.IsValid(state.ManagedKey)) return false;
            try
            {
                size = KeyOffset + StrictUtf8.GetByteCount(state.ManagedKey);
            }
            catch (EncoderFallbackException)
            {
                return false;
            }
        }
        else if (!string.IsNullOrEmpty(state.ManagedKey)) return false;

        payload = new byte[size];
        payload[0] = playerId;
        payload[1] = active ? (byte)1 : (byte)0;
        payload[2] = (byte)state.Channel;
        payload[3] = (byte)phase;
        if (state.Channel == VoiceTeamRadioChannel.External)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(HeaderBytes), checked((ushort)(size - KeyOffset)));
            StrictUtf8.GetBytes(state.ManagedKey, payload.AsSpan(KeyOffset));
        }
        return true;
    }

    internal static bool TryDecodePayload(
        ReadOnlySpan<byte> payload, byte playerId, out VoiceRadioState state, out VoiceGamePhase phase)
    {
        state = VoiceRadioState.None;
        phase = VoiceGamePhase.Unknown;
        if (playerId == byte.MaxValue || payload.Length < HeaderBytes || payload[0] != playerId || payload[1] > 1)
            return false;

        bool active = payload[1] == 1;
        var channel = (VoiceTeamRadioChannel)payload[2];
        var advertisedPhase = (VoiceGamePhase)payload[3];
        if (!IsValidPhase(active, advertisedPhase) || active != (channel != VoiceTeamRadioChannel.None))
            return false;

        if (channel == VoiceTeamRadioChannel.External)
        {
            if (payload.Length < KeyOffset || payload.Length > KeyOffset + 3 * VoiceManagedRadioWireKey.MaxLength ||
                BinaryPrimitives.ReadUInt16LittleEndian(payload[HeaderBytes..]) != payload.Length - KeyOffset)
                return false;
            try
            {
                state = VoiceRadioState.Managed(StrictUtf8.GetString(payload[KeyOffset..]));
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
            if (!state.IsActive) return false;
        }
        else
        {
            if (payload.Length != HeaderBytes || channel != VoiceTeamRadioChannels.Normalize(channel)) return false;
            state = VoiceRadioState.BuiltIn(channel);
        }

        phase = advertisedPhase;
        return true;
    }
}
