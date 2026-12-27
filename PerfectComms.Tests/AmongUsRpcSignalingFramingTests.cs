using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class AmongUsRpcSignalingFramingTests
{
    private const string Audio = "v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=rtpmap:111 opus/48000/2\r\n";

    [Fact]
    public void EverySignalRetainsItsScopedBodyAndExactDecodedLength()
    {
        foreach (var type in Enum.GetValues<SignalMsgType>())
        {
            byte[] payload = type switch
            {
                SignalMsgType.Hello => SignalPayload.Hello(9, 9, 41),
                SignalMsgType.Candidate => SignalPayload.Candidate(41, 99, "candidate:4 1 udp 2122260223 192.0.2.5 4050 typ host"),
                SignalMsgType.IceMode => SignalPayload.IceMode(41, 99, true),
                SignalMsgType.Offer or SignalMsgType.IceRestartOffer => SignalPayload.Sdp(41, 99, "offer", Audio),
                SignalMsgType.Answer => SignalPayload.Sdp(41, 99, "answer", Audio),
                _ => SignalPayload.Control(41, 99)
            };
            var frame = AmongUsRpcSignaling.Frame(type, payload);
            Assert.Equal((byte)type, frame[0]);
            Assert.Equal(payload.Length, BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(1)));
            if (type is not (SignalMsgType.Offer or SignalMsgType.Answer or SignalMsgType.IceRestartOffer))
                Assert.Equal(payload, frame[3..]);
            Assert.True(AmongUsRpcSignaling.TryParse(frame, out var received, out var body));
            Assert.Equal(type, received);
            Assert.Equal(payload, body);
            for (int size = 0; size < frame.Length; size++) AssertRejected(frame[..size]);
            AssertRejected([.. frame, 0]);
            frame[2] ^= 1;
            AssertRejected(frame);
        }
    }

    [Fact]
    public void MaximumAudioDescriptionsRoundTripWithoutCompressingIce()
    {
        foreach (var type in new[] { SignalMsgType.Offer, SignalMsgType.Answer, SignalMsgType.IceRestartOffer })
        {
            string name = type == SignalMsgType.Answer ? "answer" : "offer";
            var text = Audio + "a=x:";
            text = text.PadRight(VoiceProtocol.MaxSdpPayloadBytes - 20 - name.Length, 'a');
            byte[] payload = SignalPayload.Sdp(77, 45, name, text);
            Assert.Equal(VoiceProtocol.MaxSdpPayloadBytes, payload.Length);
            var frame = AmongUsRpcSignaling.Frame(type, payload);
            Assert.True(frame.Length < payload.Length);
            Assert.Equal(0x1f, frame[3]);
            Assert.Equal(0x8b, frame[4]);
            Assert.True(AmongUsRpcSignaling.TryParse(frame, out _, out var body));
            Assert.True(SignalPayload.TryReadScopedSdp(body, out long session, out long negotiation, out var kind, out var sdp));
            Assert.Equal((77L, 45L, name, text), (session, negotiation, kind, sdp));
            Assert.Throws<ArgumentException>(() => AmongUsRpcSignaling.Frame(type, [.. payload, 1]));
            foreach (int index in new[] { 3, 4, 5, 6, frame.Length - 8, frame.Length - 1 })
            {
                frame[index] ^= 1;
                AssertRejected(frame);
                frame[index] ^= 1;
            }
        }
        var ice = SignalPayload.Candidate(1, 1, string.Empty);
        Assert.Equal(ice, AmongUsRpcSignaling.Frame(SignalMsgType.Candidate, ice)[3..]);
    }

    [Fact]
    public void RejectsUnknownTypesUnscopedControlsOversizedBodiesAndFalseLengths()
    {
        (SignalMsgType type, int bytes)[] invalid =
        [
            ((SignalMsgType)255, 16), (SignalMsgType.Bye, 0), (SignalMsgType.Hello, 8),
            (SignalMsgType.Restart, 17), (SignalMsgType.IceMode, 16), (SignalMsgType.IceMode, 18),
            (SignalMsgType.IceRestartRequest, 15), (SignalMsgType.Candidate, 17),
            (SignalMsgType.Candidate, VoiceProtocol.MaxCandidatePayloadBytes + 1),
            (SignalMsgType.Offer, 20), (SignalMsgType.Answer, VoiceProtocol.MaxSdpPayloadBytes + 1)
        ];
        foreach (var (type, bytes) in invalid)
        {
            Assert.Throws<ArgumentException>(() => AmongUsRpcSignaling.Frame(type, new byte[bytes]));
            var frame = new byte[3 + bytes];
            frame[0] = (byte)type;
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1), (ushort)bytes);
            AssertRejected(frame);
        }
        AssertRejected(new byte[AmongUsRpcSignaling.MaxFrameBytes + 1]);
    }

    [Fact]
    public void HighlyCompressibleDataCannotExceedTheDeclaredOutputEvenWithAForgedFooter()
    {
        using var stream = new MemoryStream();
        stream.Position = 3;
        using (var gzip = new GZipStream(stream, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(new byte[256 * 1024]);
        byte[] frame = stream.ToArray();
        frame[0] = (byte)SignalMsgType.Offer;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1), VoiceProtocol.MaxSdpPayloadBytes);
        AssertRejected(frame);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(frame.Length - 4), VoiceProtocol.MaxSdpPayloadBytes);
        AssertRejected(frame);
    }

    private static void AssertRejected(byte[] frame)
    {
        Assert.False(AmongUsRpcSignaling.TryParse(frame, out _, out var payload));
        Assert.Empty(payload);
    }
}
