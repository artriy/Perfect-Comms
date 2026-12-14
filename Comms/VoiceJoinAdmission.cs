using System;
using System.Buffers;
using System.Text;

namespace VoiceChatPlugin.VoiceChat;

internal enum VoiceJoinMarker
{
    Malformed,
    Foreign,
    Absent,
    Mismatch,
    Exact
}

internal readonly record struct VoiceJoinAdmission(int ClientId, VoiceJoinMarker Marker, string? ClientVersion = null)
{
    internal const string Magic = "PCV1";
    internal const byte KickReasonFlag = 240;
    internal const int MaxFrameBytes = 1024;
    private const int MaxVersionBytes = 64;

    internal bool Installed => Marker == VoiceJoinMarker.Exact;

    internal bool Allowed(bool requirePerfectComms)
        => Installed || (!requirePerfectComms && Marker == VoiceJoinMarker.Absent);

    internal static VoiceJoinAdmission ClassifyScene(ReadOnlySpan<byte> frame, string expectedVersion)
    {
        if (frame.Length > MaxFrameBytes || !TryReadPacked(ref frame, out int clientId)
            || !TryReadPacked(ref frame, out int sceneLength) || sceneLength > frame.Length
            || !IsText(frame[..sceneLength], multiline: false))
            return new(-1, VoiceJoinMarker.Malformed);

        frame = frame[sceneLength..];
        if (frame.IsEmpty) return new(clientId, VoiceJoinMarker.Absent);
        for (int i = 0; i < Magic.Length; i++)
        {
            if (i == frame.Length) return new(clientId, VoiceJoinMarker.Malformed);
            if (frame[i] != Magic[i]) return new(clientId, VoiceJoinMarker.Foreign);
        }

        frame = frame[Magic.Length..];
        if (!TryReadPacked(ref frame, out int versionLength) || versionLength is 0 or > MaxVersionBytes
            || versionLength != frame.Length)
            return new(clientId, VoiceJoinMarker.Malformed);

        bool matches = expectedVersion.Length == versionLength;
        for (int i = 0; i < versionLength; i++)
        {
            char c = (char)frame[i];
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '.' or '-' or '+'))
                return new(clientId, VoiceJoinMarker.Malformed);
            if (matches && c != expectedVersion[i]) matches = false;
        }
        return matches
            ? new(clientId, VoiceJoinMarker.Exact)
            : new(clientId, VoiceJoinMarker.Mismatch, Encoding.ASCII.GetString(frame));
    }

    internal static bool TryReadKickReason(ReadOnlySpan<byte> frame, out string? reason)
    {
        reason = null;
        if (frame.IsEmpty || frame.Length > MaxFrameBytes || frame[0] != KickReasonFlag) return false;
        frame = frame[1..];
        if (!TryReadPacked(ref frame, out int length) || length != frame.Length || !IsText(frame, multiline: true))
            return false;
        reason = Encoding.UTF8.GetString(frame);
        return true;
    }

    private static bool TryReadPacked(ref ReadOnlySpan<byte> frame, out int value)
    {
        value = 0;
        for (int shift = 0; shift <= 28 && !frame.IsEmpty; shift += 7)
        {
            byte part = frame[0];
            frame = frame[1..];
            if (shift == 28 && part > 7) return false;
            value |= (part & 0x7f) << shift;
            if (part < 0x80) return shift == 0 || part != 0;
        }
        return false;
    }

    private static bool IsText(ReadOnlySpan<byte> bytes, bool multiline)
    {
        bool hasText = false;
        while (!bytes.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(bytes, out var rune, out int consumed) != OperationStatus.Done) return false;
            if (Rune.IsControl(rune) && !(multiline && rune.Value is '\r' or '\n')) return false;
            if (!Rune.IsWhiteSpace(rune)) hasText = true;
            bytes = bytes[consumed..];
        }
        return hasText;
    }
}
