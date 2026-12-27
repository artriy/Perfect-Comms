using System;
using System.Security.Cryptography;
using System.Threading;
using BepInEx.Configuration;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class VoiceStatusApi : IDisposable
{
    private readonly int _port;
    private VoiceStatusServer? _server;
    private VoiceStatusProjection? _projection;
    private VoiceStatusPlayer[] _published = [];
    private bool _configuring;

    internal ConfigEntry<bool> Enabled { get; }
    internal ConfigEntry<bool> Share { get; }
    internal ConfigEntry<string> Token { get; }
    internal bool Running => _server?.IsRunning == true;
    internal int ClientCount => _server?.ClientCount ?? 0;
    internal string Address => $"ws://127.0.0.1:{_server?.Port ?? _port}/";
    internal string OverlayUrl => $"http://127.0.0.1:{_server?.Port ?? _port}/overlay#{Token.Value}";

    internal VoiceStatusApi(ConfigFile config, int port = VoiceStatusServer.DefaultPort)
    {
        _port = port;
        const string section = "External Voice API";
        Enabled = config.Bind(section, "Enabled", false,
            new ConfigDescription("Allow apps with your token on this device to read names and voice status. No audio or remote controls."));
        Share = config.Bind(section, "ShareMuteDeafen", false,
            new ConfigDescription("Send your manual mute and deafen flags to compatible voice players, even outside hearing range. They can use them in overlays. Does not enable the local API."));
        Token = config.Bind(section, "AccessToken", "",
            new ConfigDescription("Private local access token. Do not share this file or the OBS overlay URL."));
    }

    internal void ReplaceToken() => Token.Value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    internal void Configure()
    {
        if (_configuring) return;
        _configuring = true;
        try
        {
            Stop();
            if (!Enabled.Value) return;
            if (!VoiceStatusServer.IsValidToken(Token.Value)) ReplaceToken();
            _server = new VoiceStatusServer(Token.Value, _port);
        }
        catch (Exception ex)
        {
            VoiceDiagnostics.DebugWarning($"[VC] External Voice API unavailable: {ex.GetType().Name}");
        }
        finally
        {
            _configuring = false;
        }
    }

    internal void Tick(VoiceChatRoom? room)
    {
        try
        {
            if (_server == null && !Share.Value && !VoiceStatusRpc.HasPendingRevocations)
            {
                VoiceStatusRpc.Reset();
                return;
            }

            long nowMs = Environment.TickCount64;
            var snapshot = room?.CurrentSnapshot;
            VoiceSelfStatus? shared = Share.Value && room != null
                ? new(VoiceChatHudState.IsMuted, VoiceChatHudState.IsSpeakerMuted) : null;
            if (room?.StatusBackend is not { } backend || snapshot == null ||
                !VoiceMembership.IsCurrent(room.SnapshotGameId, snapshot.LocalClientId) || !VoiceMembership.Ready ||
                VoiceRoomLifetimeGate.IsExplicitDisconnectLatched || snapshot.Phase != VoiceSceneState.ResolvePhase())
            {
                VoiceStatusRpc.Tick(null, shared, nowMs);
                Clear();
                return;
            }

            VoiceStatusRpc.Tick(snapshot, shared, nowMs);
            if (_server is not { ClientCount: > 0 } server)
            {
                _projection = null;
                _published = [];
                return;
            }

            var overlay = VoiceOverlayState.Current(room);
            var privacy = VoiceIdentityPrivacyRuntime.Current(overlay, snapshot.Phase);
            var local = overlay.Local;
            if (room.Mute || !backend.CanReportLocalSpeech) local = local with { IsSpeaking = false };
            _projection ??= new VoiceStatusProjection(backend.GetVoiceStatusPeer, VoiceIdentityPrivacyRuntime.Peek);
            var players = _projection.Project(room.SnapshotGameId, snapshot, local, overlay.RemotePlayers,
                privacy.HideAllForViewer || privacy.DimAll, nowMs);
            if (!ReferenceEquals(players, _published) || server.NeedsSnapshot)
            {
                server.Publish(players);
                _published = players;
            }
        }
        catch (Exception ex)
        {
            Clear();
            VoiceDiagnostics.DebugWarning($"[VC] Voice status unavailable: {ex.GetType().Name}");
        }
    }

    internal void Clear()
    {
        _projection = null;
        if (_server is { } server && (_published.Length != 0 || server.NeedsSnapshot))
            server.Publish([]);
        _published = [];
    }

    private void Stop()
    {
        Interlocked.Exchange(ref _server, null)?.Dispose();
        _projection = null;
        _published = [];
    }

    public void Dispose() => Stop();
}
