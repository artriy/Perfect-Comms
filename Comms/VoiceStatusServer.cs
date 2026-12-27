using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace VoiceChatPlugin.VoiceChat;

internal sealed class VoiceStatusServer : IDisposable
{
    internal const int DefaultPort = 29420;
    private const int MaxConnections = 8;
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(5);
    private readonly TcpListener _listener;
    private readonly string _token;
    private readonly object _gate = new();
    private HashSet<TcpClient>? _connections = new();
    private int _authenticated;
    private VoiceStatusPlayer[]? _latest;
    private TaskCompletionSource? _changed;

    internal VoiceStatusServer(string token, int port = DefaultPort)
    {
        if (!IsValidToken(token))
            throw new ArgumentException("Expected a 64-character uppercase hexadecimal token.", nameof(token));

        _token = token;
        _listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            _listener.Start(MaxConnections);
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }
        catch
        {
            _listener.Stop();
            throw;
        }
        _ = Task.Run(AcceptAsync);
    }

    internal static bool IsValidToken(string? token)
    {
        if (token is not { Length: 64 }) return false;
        foreach (char c in token)
            if (c is not (>= '0' and <= '9' or >= 'A' and <= 'F')) return false;
        return true;
    }

    internal int Port { get; }
    internal int ClientCount { get { lock (_gate) return _connections == null ? 0 : _authenticated; } }
    internal bool IsRunning { get { lock (_gate) return _connections != null; } }
    internal bool NeedsSnapshot { get { lock (_gate) return _connections != null && _authenticated > 0 && _latest == null; } }

    internal void Publish(VoiceStatusPlayer[] players)
    {
        TaskCompletionSource? changed;
        lock (_gate)
        {
            if (_connections == null || _authenticated == 0) return;
            _latest = players;
            changed = _changed;
            _changed = null;
        }
        changed?.SetResult();
    }

    public void Dispose()
    {
        HashSet<TcpClient>? connections;
        lock (_gate)
        {
            connections = _connections;
            if (connections == null) return;
            _connections = null;
            _latest = null;
        }
        _listener.Stop();
        foreach (var client in connections) client.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (IsRunning)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
                {
                    continue;
                }

                bool accepted;
                lock (_gate)
                {
                    accepted = _connections is { Count: < MaxConnections };
                    if (accepted) _connections!.Add(client);
                }
                if (accepted) _ = Task.Run(() => ServeAsync(client));
                else client.Dispose();
            }
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException)
        {
            Dispose();
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            using var timeout = new CancellationTokenSource(OperationTimeout);
            using var stream = client.GetStream();
            if (!await VoiceStatusProtocol.UpgradeAsync(stream, Port, timeout.Token).ConfigureAwait(false)) return;

            using var socket = WebSocket.CreateFromStream(stream, true, null, Timeout.InfiniteTimeSpan);
            timeout.CancelAfter(OperationTimeout);
            var close = await VoiceStatusProtocol.AuthenticateAsync(socket, _token, timeout.Token).ConfigureAwait(false);
            if (close == null)
            {
                timeout.CancelAfter(Timeout.Infinite);
                close = await StreamAsync(socket, timeout).ConfigureAwait(false);
            }
            timeout.CancelAfter(OperationTimeout);
            await socket.CloseOutputAsync(close.Value, null, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or WebSocketException or OperationCanceledException or InvalidOperationException)
        {
            return;
        }
        finally
        {
            client.Dispose();
            lock (_gate) _connections?.Remove(client);
        }
    }

    private async Task<WebSocketCloseStatus> StreamAsync(WebSocket socket, CancellationTokenSource timeout)
    {
        lock (_gate)
        {
            if (_connections == null) return WebSocketCloseStatus.EndpointUnavailable;
            _authenticated++;
        }
        try
        {
            var frames = new VoiceStatusProtocol.Frames();
            var incoming = socket.ReceiveAsync(new ArraySegment<byte>(new byte[1]), CancellationToken.None);
            try
            {
                while (!incoming.IsCompleted)
                {
                    VoiceStatusPlayer[]? players;
                    Task changed;
                    lock (_gate)
                    {
                        players = _latest;
                        changed = (_changed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                    }
                    if (players != null && frames.Serialize(players) is { } message)
                    {
                        timeout.CancelAfter(OperationTimeout);
                        await socket.SendAsync(new ArraySegment<byte>(message), WebSocketMessageType.Text, true, timeout.Token)
                            .ConfigureAwait(false);
                        timeout.CancelAfter(Timeout.Infinite);
                    }
                    await Task.WhenAny(incoming, changed).ConfigureAwait(false);
                }
            }
            catch
            {
                socket.Abort();
                await incoming.ConfigureAwait(false);
                throw;
            }
            var result = await incoming.ConfigureAwait(false);
            return result.MessageType == WebSocketMessageType.Close
                ? WebSocketCloseStatus.NormalClosure
                : WebSocketCloseStatus.PolicyViolation;
        }
        finally
        {
            lock (_gate)
            {
                if (--_authenticated == 0) _latest = null;
            }
        }
    }
}
