using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceReactorRpcTests
{
    [Fact]
    public void StandalonePluginDoesNotRequireReactorOrAdvertiseServerSupport()
    {
        Assert.DoesNotContain(typeof(VoiceReactorRpc).Assembly.GetReferencedAssemblies(), a => a.Name == "Reactor");
        Assert.False(VoiceReactorRpc.ServerSupported);
    }

    [Theory]
    [InlineData(1024, 176, true)]
    [InlineData(1024, 177, false)]
    [InlineData(1023, 177, true)]
    [InlineData(1025, 32, false)]
    [InlineData(31, 32, true)]
    [InlineData(30, 32, false)]
    [InlineData(0, 32, false)]
    [InlineData(1024, -1, false)]
    [InlineData(1024, int.MaxValue, false)]
    [InlineData(int.MaxValue, 64, false)]
    public void EnforcesPacketLimitAndActualReactorEnvelopeSize(int packetBytes, int headerBytes, bool fits)
    {
        Assert.Equal(fits, VoiceRpc.FitsEnvelope(packetBytes, headerBytes));
    }
}
