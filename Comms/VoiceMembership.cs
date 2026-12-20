using System;
using System.Collections.Generic;
using InnerNet;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceMembership
{
    private static VoiceRoster _roster = new();
    private static readonly HashSet<int> Present = new();
    private static readonly List<int> Departed = new();
    private static VoiceSeat _intent;
    private static int _gameId;
    private static int _localId = -1;
    private static int _hostId = -1;
    private static bool _promoted;
    private static bool _unmanaged;
    private static long _authoritySince;
    private static long _nextPoll;
    internal static int Revision { get; private set; }
    internal static bool Suspended { get; private set; }
    internal static bool JoinedVoice => _gameId == 0 || _intent.Joined;
    internal static bool MediaEnabled => JoinedVoice && !Suspended;
    internal static bool CanToggleVoice => _gameId != 0 && VoiceJoinGuard.Healthy;
    internal static bool RequirePerfectComms => VoiceJoinGuard.ReactorPresent || _roster.Required;
    internal static bool HasRoster => _hostId >= 0 && _roster.HostId == _hostId;
    internal static bool Ready => _unmanaged || (!Suspended && _roster.Acknowledged(_localId, _intent));
    internal static bool Unmanaged => _unmanaged;
    internal static bool NeedsRequest => !HasRoster || !_roster.Acknowledged(_localId, _intent);
    internal static bool CanRequest => _hostId >= 0 && (_roster.HostId < 0 || _roster.Includes(_hostId));
    internal static VoiceSeat Intent => _intent;
    internal static VoiceRoster Roster => _roster;
    internal static bool IsParticipant(int id) => _gameId == 0 || (id == _localId ? MediaEnabled :
        _unmanaged || (!Suspended && _roster.Active(id)));
    internal static bool CanExchangeVoice(int id) => MediaEnabled &&
        (_gameId == 0 || _unmanaged || (_roster.Acknowledged(_localId, _intent) && _roster.Active(id)));

    internal static void BeginSession()
    {
        var client = AmongUsClient.Instance;
        if (client == null || client.GameId == 0 || (_gameId == client.GameId && _localId == client.ClientId)) return;
        EndSession();
        _gameId = client.GameId;
        _localId = client.ClientId;
        _intent = new VoiceSeat(1, VoiceSettings.Instance?.AutoJoinVoice.Value ?? true);
        _authoritySince = Environment.TickCount64;
        Tick();
    }

    internal static void EndSession()
    {
        _gameId = 0;
        _localId = _hostId = -1;
        _roster = new VoiceRoster();
        Present.Clear();
        Departed.Clear();
        _promoted = _unmanaged = Suspended = false;
        _nextPoll = 0;
        Revision++;
    }

    internal static void RecordAdmission(int clientId, bool installed)
    {
        if (_gameId == 0 || clientId == _localId) return;
        _roster.Admit(clientId, installed);
        _nextPoll = 0;
    }

    internal static void Tick()
    {
        var client = AmongUsClient.Instance;
        if (_gameId == 0 || client == null || client.GameId != _gameId || client.ClientId < 0) return;
        var now = Environment.TickCount64;
        _localId = client.ClientId;
        var host = client.AmHost ? _localId : VoiceHostAuthority.ResolveLiveHostClientId();
        if (_hostId != host)
        {
            _promoted = client.AmHost && _roster.HostId < 0 && (_hostId >= 0 || _unmanaged);
            _hostId = host;
            _authoritySince = now;
            _unmanaged = false;
            _nextPoll = 0;
            if (client.AmHost)
            {
                _roster.Promote(_localId, _intent, VoiceJoinGuard.ReactorPresent);
                Suspended = false;
            }
            Revision++;
        }
        if (!client.AmHost)
        {
            if (!HasRoster && !Suspended && !_unmanaged && now - _authoritySince >= 10_000)
            {
                _unmanaged = _roster.HostId < 0 && !VoiceJoinGuard.ReactorPresent && !VoiceRoomSettingsState.RemoteSnapshot.HasValue;
                Suspended = !_unmanaged;
                Revision++;
                if (Suspended) VoiceChatHudState.ShowToastThreadSafe("Voice paused: waiting for a Perfect Comms host.");
            }
            return;
        }
        if (now < _nextPoll || client.allClients == null) return;
        _nextPoll = now + 250;
        Present.Clear();
        foreach (var remote in client.allClients)
        {
            if (remote == null || remote.Id < 0) continue;
            Present.Add(remote.Id);
            if (VoiceJoinGuard.ReactorPresent) _roster.Admit(remote.Id, true);
        }
        if (!Present.Contains(_localId)) return;
        Departed.Clear();
        foreach (int id in _roster.Installed)
            if (!Present.Contains(id) && client.GameState == InnerNetClient.GameStates.Joined && LobbyBehaviour.Instance != null)
                Departed.Add(id);
        foreach (int id in Departed) _roster.Admit(id, false);
    }

    internal static void SetJoinedVoice(bool joined)
    {
        if (!CanToggleVoice || joined == _intent.Joined) return;
        if (joined && _intent.Sequence == 1 && VoiceSettings.Instance is { } settings)
            VoiceChatHudState.ApplySessionPreferences(settings);
        _intent = new VoiceSeat(_intent.Sequence + 1, joined);
        if (_hostId == _localId) _roster.SetParticipation(_localId, _intent);
        Revision++;
        VoiceChatRoom.Current?.OnParticipationChanged();
    }

    internal static bool ReceiveIntent(int id, VoiceSeat seat)
    {
        var client = AmongUsClient.Instance;
        if (_gameId == 0 || client == null || !client.AmHost || client.GameId != _gameId ||
            id < 0 || id == _localId || client.FindClientById(id) == null) return false;
        if (_promoted || VoiceJoinGuard.ReactorPresent) _roster.Admit(id, true);
        return _roster.SetParticipation(id, seat);
    }

    internal static bool ReceiveRoster(byte[] bytes, int hostId)
    {
        var client = AmongUsClient.Instance;
        if (_gameId == 0 || client == null || client.GameId != _gameId || client.ClientId != _localId ||
            hostId < 0 || hostId == _localId || VoiceHostAuthority.ResolveLiveHostClientId() != hostId ||
            !VoiceRoster.TryDecode(bytes, _gameId, hostId, _localId, VoiceJoinGuard.ReactorPresent, out var next) ||
            (_roster.HostId == hostId && next.Revision < _roster.Revision)) return false;
        bool changed = !HasRoster || _roster.HostId != hostId || next.Revision != _roster.Revision;
        _roster = next;
        _hostId = hostId;
        Suspended = _unmanaged = false;
        if (changed) Revision++;
        return true;
    }

    private static int UnconfirmedCount()
    {
        var client = AmongUsClient.Instance;
        int count = 0;
        bool foundLocal = false;
        foreach (var remote in client.allClients)
        {
            if (remote != null && remote.Id == _localId) foundLocal = true;
            if (remote == null || !_roster.Includes(remote.Id)) count++;
        }
        return foundLocal ? count : -1;
    }

    internal static VoiceRoster? HostedLobby
    {
        get
        {
            if (_gameId == 0 || _hostId != _localId || !HasRoster) return null;
            var client = AmongUsClient.Instance;
            return client != null && client.AmHost && client.ClientId == _localId && client.GameId == _gameId &&
                client.GameState == InnerNetClient.GameStates.Joined && LobbyBehaviour.Instance != null && client.allClients != null
                ? _roster : null;
        }
    }

    internal static string RequirementHint
    {
        get
        {
            if (VoiceJoinGuard.ReactorPresent) return "Required by Reactor. This setting is locked.";
            if (!VoiceJoinGuard.Healthy) return "Unavailable: the game join hooks did not load.";
            if (HostedLobby == null) return "Only the host can change this in the lobby.";
            int unknown = UnconfirmedCount();
            if (unknown < 0 || (unknown > 0 && RequirePerfectComms)) return "Waiting for players to finish joining.";
            if (unknown == 1) return "One player is joining or doesn't have the mod.";
            if (unknown > 1) return $"{unknown} players are joining or don't have the mod.";
            return string.Empty;
        }
    }

    internal static bool TrySetRequired(bool required)
    {
        if (!VoiceJoinGuard.Healthy || HostedLobby == null ||
            !_roster.SetRequired(required, VoiceJoinGuard.ReactorPresent, UnconfirmedCount())) return false;
        Revision++;
        return true;
    }
}
