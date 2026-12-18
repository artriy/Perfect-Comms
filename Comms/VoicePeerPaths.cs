using System;
using System.Collections.Generic;
using System.Globalization;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoicePeerPaths
{
    private readonly record struct Path(int Generation, string Label, bool Disconnected);
    private static readonly Dictionary<int, Path> Paths = new();
    private static object? _session;

    internal static string Label(int clientId)
    {
        lock (Paths) return Paths.TryGetValue(clientId, out var path) ? path.Label : string.Empty;
    }

    internal static void Start(object session)
    {
        lock (Paths)
        {
            Paths.Clear();
            _session = session;
        }
    }

    internal static void Stop(object session)
    {
        lock (Paths)
        {
            if (_session != session) return;
            Paths.Clear();
            _session = null;
        }
    }

    internal static bool HasPeers(object session)
    {
        lock (Paths) return _session == session && Paths.Count != 0;
    }

    internal static void Add(object session, string peerId, int generation)
    {
        if (!TryClientId(peerId, out int id) || generation <= 0) return;
        lock (Paths)
        {
            if (_session != session || Paths.TryGetValue(id, out var current) && current.Generation >= generation) return;
            Paths[id] = new Path(generation, "Connecting", false);
        }
    }

    internal static void Remove(object session, string peerId, int generation)
    {
        if (!TryClientId(peerId, out int id)) return;
        lock (Paths)
        {
            if (_session == session && Paths.TryGetValue(id, out var path) && path.Generation == generation)
                Paths.Remove(id);
        }
    }

    internal static void State(object session, string peerId, int generation, string state)
    {
        if (!TryClientId(peerId, out int id)) return;
        lock (Paths)
        {
            if (_session != session || !Paths.TryGetValue(id, out var path) || path.Generation != generation) return;
            if (state is "connected" or "completed")
            {
                if (path.Disconnected) Paths[id] = new Path(generation, "Connecting", false);
            }
            else if (state is "disconnected" or "closed" or "failed")
                Paths[id] = new Path(generation, string.Empty, true);
            else Paths[id] = new Path(generation, "Connecting", false);
        }
    }

    internal static bool Selected(object session, string peerId, int generation, string? local, string? remote)
    {
        if (!TryClientId(peerId, out int id)) return false;
        string label = local == "relay" || remote == "relay" ? "Relay" :
            IsDirect(local) && IsDirect(remote) ? "Direct" : "Connecting";
        lock (Paths)
        {
            if (_session != session || !Paths.TryGetValue(id, out var path) || path.Generation != generation ||
                path.Disconnected || path.Label == label) return false;
            Paths[id] = path with { Label = label };
            return true;
        }
    }

    private static bool IsDirect(string? type) => type is "host" or "srflx" or "prflx";

    private static bool TryClientId(string peerId, out int id) =>
        int.TryParse(peerId, NumberStyles.None, CultureInfo.InvariantCulture, out id) &&
        (peerId.Length == 1 || peerId[0] != '0');
}
