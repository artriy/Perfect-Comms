using System;
using System.Text.Json;
using VoiceChatPlugin.VoiceChat;
using Xunit;

[CollectionDefinition("Voice peer paths", DisableParallelization = true)]
public sealed class VoicePeerPathsCollection { }

[Collection("Voice peer paths")]
public sealed class VoicePeerPathsTests : IDisposable
{
    private readonly object _session = new();

    public VoicePeerPathsTests()
    {
        VoicePeerPaths.Start(_session);
        VoicePeerPaths.Add(_session, "451", 7);
    }

    public void Dispose() => VoicePeerPaths.Stop(_session);

    [Theory]
    [InlineData("host", "srflx", "connected", "succeeded", "pair", "Direct")]
    [InlineData("prflx", "host", "completed", "", "pair", "Direct")]
    [InlineData("relay", "host", "connected", "succeeded", "pair", "Relay")]
    [InlineData("host", "relay", "connected", "succeeded", "pair", "Relay")]
    [InlineData("host", "unknown", "connected", "succeeded", "pair", "Connecting")]
    [InlineData("host", "host", "checking", "succeeded", "pair", "Connecting")]
    [InlineData("host", "host", "connected", "failed", "pair", "Connecting")]
    [InlineData("host", "host", "connected", "succeeded", "", "Connecting")]
    public void OnlySelectedPairsDetermineRoute(string local, string remote, string ice, string state, string pair, string expected)
    {
        using var doc = JsonDocument.Parse($$"""
            {"network_paths":[{
              "peer_id":"451","generation":7,"candidate_pair_id":"{{pair}}",
              "candidate_state":"{{state}}","ice_connection_state":"{{ice}}",
              "local_candidate_type":"{{local}}","remote_candidate_type":"{{remote}}"
            }]}
            """);
        SidecarVoiceClient.ReadSelectedPaths(_session, doc.RootElement);
        Assert.Equal(expected, VoicePeerPaths.Label(451));
        Assert.Equal(string.Empty, VoicePeerPaths.Label(195));
    }

    [Fact]
    public void RemovingThePriorGenerationClearsItsPathBeforeAnAnswererRejoins()
    {
        VoicePeerPaths.Selected(_session, "451", 7, "host", "relay");
        Assert.Equal("Relay", VoicePeerPaths.Label(451));
        VoicePeerPaths.Remove(_session, "451", 8);
        VoicePeerPaths.Selected(_session, "451", 7, "host", "host");
        Assert.Equal(string.Empty, VoicePeerPaths.Label(451));
        Assert.False(VoicePeerPaths.HasPeers(_session));
    }

    [Fact]
    public void DelayedPathAndRemovalCannotReplaceNewGenerationOrLobby()
    {
        VoicePeerPaths.Selected(_session, "451", 7, "host", "relay");
        VoicePeerPaths.Add(_session, "451", 8);
        VoicePeerPaths.Selected(_session, "451", 7, "host", "host");
        VoicePeerPaths.Remove(_session, "451", 7);
        VoicePeerPaths.Selected(_session, "0451", 8, "host", "host");
        Assert.Equal("Connecting", VoicePeerPaths.Label(451));
        VoicePeerPaths.Selected(_session, "451", 8, "host", "host");
        Assert.Equal("Direct", VoicePeerPaths.Label(451));
        VoicePeerPaths.State(_session, "451", 8, "disconnected");
        VoicePeerPaths.Selected(_session, "451", 8, "host", "host");
        Assert.Equal(string.Empty, VoicePeerPaths.Label(451));
        VoicePeerPaths.State(_session, "451", 8, "connected");
        Assert.Equal("Connecting", VoicePeerPaths.Label(451));
        VoicePeerPaths.Selected(_session, "451", 8, "relay", "host");
        Assert.Equal("Relay", VoicePeerPaths.Label(451));
        var next = new object();
        VoicePeerPaths.Start(next);
        try
        {
            Assert.Equal(string.Empty, VoicePeerPaths.Label(451));
            VoicePeerPaths.Add(next, "451", 8);
            VoicePeerPaths.Selected(_session, "451", 8, "host", "host");
            VoicePeerPaths.Stop(_session);
            Assert.Equal("Connecting", VoicePeerPaths.Label(451));
            VoicePeerPaths.Remove(next, "451", 8);
            VoicePeerPaths.Selected(next, "451", 8, "relay", "host");
            Assert.Equal(string.Empty, VoicePeerPaths.Label(451));
        }
        finally { VoicePeerPaths.Stop(next); }
    }
}
