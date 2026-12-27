using System;
using System.Collections.Generic;
using InnerNet;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceMembership
{
    private static VoiceRoster _roster = new();
    private static VoiceOfficialGuest? _officialJoin;
    private static readonly HashSet<int> Present = new();
    private static readonly HashSet<int> ObservedGuests = new();
    private static int _gameId;
    private static int _localId = -1;
    private static int _hostId = -1;
    private static bool _wasGuest;
    private static bool _unmanaged;
    private static long _authoritySince;
    private static long _nextPoll;
    internal static bool MediaEnabled { get; private set; } = true;
    internal static bool RequirePerfectComms => VoiceJoinGuard.AllClientsRequired || _roster.Required;
    internal static bool HasManagedRoster => _roster.HostId >= 0;
    private static bool HasRoster => _hostId >= 0 && _roster.HostId == _hostId;
    internal static bool Ready => _unmanaged || (MediaEnabled && _roster.Active(_localId));
    internal static bool Unmanaged => _unmanaged;
    internal static bool NeedsRequest => !HasRoster || !_roster.Active(_localId);
    internal static bool CanRequest => _roster.CanRequestFrom(VoiceJoinGuard.Mode, _hostId, _localId,
        ObservedGuests.Contains(_hostId));
    internal static VoiceRoster Roster => _roster;
    internal static bool CanExchangeVoice(int id) => MediaEnabled &&
        (_gameId == 0 || (_unmanaged ? ObservedGuests.Contains(id) : _roster.Active(_localId) && _roster.Active(id)));

    internal static bool IsCurrent(int gameId, int localId) => gameId != 0 && gameId == _gameId && localId == _localId;

    internal static VoiceStatusSession StatusSession =>
        _gameId != 0 && _localId >= 0 && _hostId >= 0 && Ready && (HasRoster || _unmanaged)
            ? new(_gameId, VoiceRoomLifetimeGate.CurrentSessionGeneration, _hostId, _localId)
            : default;

    internal static bool CanSend(VoiceRpcKind kind, int target) => kind switch
    {
        VoiceRpcKind.SettingsRequest => VoiceJoinGuard.Mode == VoiceNetworkMode.AwaitingHost
            ? _officialJoin?.HostId == target : CanRequest && target == _hostId,
        VoiceRpcKind.SettingsSnapshot => _localId == _hostId && _roster.Includes(target),
        VoiceRpcKind.Radio or VoiceRpcKind.Signal => CanExchangeVoice(target),
        VoiceRpcKind.Status => StatusSession.GameId != 0 && CanExchangeVoice(target),
        _ => false
    };

    internal static bool CanReceive(VoiceRpcKind kind, int sender, ReadOnlySpan<byte> chunk) => kind switch
    {
        VoiceRpcKind.SettingsRequest => _roster.CanConfirm(sender) || VoiceJoinGuard.AllClientsRequired,
        VoiceRpcKind.SettingsSnapshot => true,
        VoiceRpcKind.Radio => CanExchangeVoice(sender),
        VoiceRpcKind.Status => StatusSession.GameId != 0 && CanExchangeVoice(sender),
        VoiceRpcKind.Signal => CanExchangeVoice(sender) ||
            (VoiceJoinGuard.Mode == VoiceNetworkMode.Standalone && !HasManagedRoster &&
             sender != _hostId && chunk.Length == 19 && chunk[0] == (byte)SignalMsgType.Hello),
        _ => false
    };

    internal static void ObserveHello(int sender, byte[] frame)
    {
        if (AmongUsRpcSignaling.TryParse(frame, out var type, out var body) && type == SignalMsgType.Hello &&
            SignalPayload.TryReadHello(body, out int version, out int minimum, out _) &&
            VoiceProtocol.IsCompatible(version, minimum)) ObservedGuests.Add(sender);
    }

    internal static void PlayerLeft(int id)
    {
        if (_officialJoin?.HostId == id) _officialJoin = null;
        ObservedGuests.Remove(id);
        VoiceRpc.Forget(id);
        VoiceChatRoom.Current?.ForgetClient(id);
        _roster.RemoveDeparted(id);
        AmongUsRpcSignaling.RemoveDeferredHello(id, "player-left");
    }

    internal static void BeginSession()
    {
        var client = AmongUsClient.Instance;
        if (client == null || client.GameId == 0) return;
        EndSession();
        _gameId = client.GameId;
        _localId = client.ClientId;
        _authoritySince = Environment.TickCount64;
        MediaEnabled = VoiceJoinGuard.Mode != VoiceNetworkMode.AwaitingHost;
        Tick();
    }

    internal static void EndSession()
    {
        _gameId = 0;
        _officialJoin = null;
        _localId = _hostId = -1;
        _roster = new VoiceRoster();
        Present.Clear();
        ObservedGuests.Clear();
        VoiceRpc.Reset();
        _wasGuest = _unmanaged = false;
        MediaEnabled = true;
        _nextPoll = 0;
    }

    internal static void RecordAdmission(int clientId, bool installed)
    {
        if (_gameId == 0 || clientId == _localId) return;
        if (_hostId != _localId) Tick();
        if (_hostId != _localId)
        {
            if (installed) ObservedGuests.Add(clientId);
            else ObservedGuests.Remove(clientId);
            return;
        }
        _roster.Admit(clientId, installed);
        _nextPoll = 0;
    }

    internal static void TickOfficialJoin()
    {
        var join = _officialJoin;
        if (join == null) return;
        long now = Environment.TickCount64;
        if (join.Expired(now))
        {
            _officialJoin = null;
            return;
        }
        if (!join.Due(now)) return;
        int host = VoiceHostAuthority.ResolveLiveHostClientId();
        if (host >= 0 && host != join.HostId)
        {
            _officialJoin = null;
            return;
        }
        bool sent = VoiceRpc.Send(join.HostId, VoiceRpcKind.SettingsRequest,
            VoiceRoomSettingsRpc.EncodeRequestPayload(_gameId, join.HostId, join.RequestId));
        join.RecordAttempt(now, sent);
    }

    internal static void Tick()
    {
        if (VoiceJoinGuard.Mode == VoiceNetworkMode.AwaitingHost) return;
        var client = AmongUsClient.Instance;
        if (_gameId == 0 || client == null || client.GameId != _gameId || client.ClientId < 0) return;
        var now = Environment.TickCount64;
        _localId = client.ClientId;
        var host = client.AmHost ? _localId : VoiceHostAuthority.ResolveLiveHostClientId();
        if (_hostId != host)
        {
            _hostId = host;
            _authoritySince = now;
            _unmanaged = false;
            _nextPoll = 0;
            if (client.AmHost)
            {
                _roster.Promote(_localId, VoiceJoinGuard.AllClientsRequired, _wasGuest);
                foreach (int id in ObservedGuests)
                    if (client.FindClientById(id) != null) _roster.Admit(id, true);
                ObservedGuests.Clear();
                _wasGuest = false;
                MediaEnabled = true;
            }
            else if (host >= 0) _wasGuest = true;
        }
        if (!client.AmHost)
        {
            if (!HasRoster && MediaEnabled && !_unmanaged && now - _authoritySince >= 10_000)
            {
                _unmanaged = _roster.CanUseLocalRules(VoiceJoinGuard.Mode, VoiceRoomSettingsState.RemoteSnapshot.HasValue);
                MediaEnabled = _unmanaged;
                if (!MediaEnabled) VoiceChatHudState.ShowToastThreadSafe("Voice paused: waiting for a Perfect Comms host.");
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
            if (VoiceJoinGuard.AllClientsRequired) _roster.Admit(remote.Id, true);
        }
        _roster.ReconcileClients(Present, client.GameState == InnerNetClient.GameStates.Joined && LobbyBehaviour.Instance != null);
    }

    internal static bool ConfirmRequester(int id)
    {
        var client = AmongUsClient.Instance;
        if (_gameId == 0 || client == null || !client.AmHost || client.GameId != _gameId ||
            id < 0 || id == _localId || client.FindClientById(id) == null) return false;
        if (_hostId != _localId) Tick();
        if (VoiceJoinGuard.AllClientsRequired) _roster.Admit(id, true);
        return _roster.Confirm(id);
    }

    internal static bool ReceiveRoster(ReadOnlySpan<byte> bytes, int hostId, Guid reply)
    {
        var client = AmongUsClient.Instance;
        bool awaiting = VoiceJoinGuard.Mode == VoiceNetworkMode.AwaitingHost;
        if (_gameId == 0 || client == null || client.GameId != _gameId || client.ClientId != _localId ||
            hostId < 0 || hostId == _localId || VoiceHostAuthority.ResolveLiveHostClientId() != hostId ||
            !VoiceRoster.TryDecode(bytes, _gameId, hostId, _localId, awaiting || VoiceJoinGuard.AllClientsRequired, out var next) ||
            !next.CanReplace(_roster)) return false;
        if (awaiting)
        {
            if (!VoiceOfficialGuest.Accept(ref _officialJoin, next, _localId, reply, Environment.TickCount64)) return false;
            VoiceJoinGuard.ConfirmOfficialGuest();
        }
        else if (reply != Guid.Empty) return false;
        _roster = next;
        ObservedGuests.Clear();
        _hostId = hostId;
        _wasGuest = true;
        _unmanaged = false;
        MediaEnabled = true;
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
            if (!VoiceJoinGuard.Healthy) return "Unavailable: the game join hooks did not load.";
            if (VoiceJoinGuard.Mode is VoiceNetworkMode.Disabled or VoiceNetworkMode.AwaitingHost)
                return "Voice networking is unavailable in this lobby.";
            if (VoiceJoinGuard.Mode == VoiceNetworkMode.Registered) return "Official voice lobbies require Perfect Comms.";
            if (VoiceJoinGuard.ReactorPresent) return "Required by Reactor. This setting is locked.";
            if (HostedLobby == null) return "Only the host can change this in the lobby.";
            int unknown = UnconfirmedCount();
            if (unknown < 0 || (unknown > 0 && RequirePerfectComms)) return "Waiting for players to finish joining.";
            if (unknown == 1) return "One player is joining or doesn't have the mod.";
            if (unknown > 1) return $"{unknown} players are joining or don't have the mod.";
            return string.Empty;
        }
    }

    internal static bool TrySetRequired(bool required)
        => VoiceJoinGuard.Healthy && HostedLobby != null && VoiceJoinGuard.Mode == VoiceNetworkMode.Standalone &&
            _roster.SetRequired(required, false, UnconfirmedCount());
}
