using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceStatusServerTests : IDisposable
{
    private static readonly string Token = new('A', 64);
    private static readonly string Auth = $"{{\"type\":\"auth\",\"token\":\"{Token}\"}}";
    private static readonly VoiceStatusPlayer Local = new("self", "A \"name\"", true, false, true, false, 0, false);
    private static readonly VoiceStatusPlayer Peer = new("peer", "Visible player", false, null, null, true, 0.25f, true);
    private const string Upgrade = "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\n" +
        "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n";
    private readonly VoiceStatusServer _server = new(Token, 0);
    private readonly CancellationTokenSource _deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private CancellationToken Cancel => _deadline.Token;
    private string Authority => $"127.0.0.1:{_server.Port}";

    public VoiceStatusServerTests() => _deadline.CancelAfter(TimeSpan.FromSeconds(15));

    public void Dispose()
    {
        _server.Dispose();
        _deadline.Dispose();
    }

    [Fact]
    public async Task FirstPublicationIsAFullSnapshotThenOnlyChangesAndRemovalsAreSent()
    {
        using var socket = await ConnectAsync($"http://{Authority}");
        Assert.Equal(0, _server.ClientCount);
        Assert.False(_server.NeedsSnapshot);
        await SendAsync(socket, Auth[..19], end: false);
        await SendAsync(socket, Auth[19..]);
        await WaitForClientsAsync(1);
        Assert.True(_server.NeedsSnapshot);

        var leaving = Peer with { Id = "leaving" };
        _server.Publish([Local, Peer, leaving]);
        Assert.False(_server.NeedsSnapshot);
        var snapshot = await ReadFrameAsync(socket, "snapshot");
        Assert.False(snapshot.TryGetProperty("removed", out _));
        Assert.Collection(snapshot.GetProperty("players").EnumerateArray(),
            p => AssertPlayer(Local, p), p => AssertPlayer(Peer, p), p => AssertPlayer(leaving, p));

        _server.Publish([Local, Peer, leaving]);
        var changed = Peer with { Muted = true, Deafened = false, Speaking = false, Level = 0, Audible = false };
        var added = Peer with { Id = "new" };
        _server.Publish([Local, changed, added]);
        var delta = await ReadFrameAsync(socket, "delta");
        Assert.Collection(delta.GetProperty("players").EnumerateArray(),
            p => AssertPlayer(changed, p), p => AssertPlayer(added, p));
        Assert.Equal("leaving", Assert.Single(delta.GetProperty("removed").EnumerateArray()).GetString());

        _server.Publish([]);
        var clear = await ReadFrameAsync(socket, "delta");
        Assert.Empty(clear.GetProperty("players").EnumerateArray());
        Assert.Equal(new[] { "self", "peer", "new" }, clear.GetProperty("removed").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task LaterClientsGetCurrentStateButReconnectAfterLastCloseRequiresFreshPublication()
    {
        using var first = await SubscribeAsync();
        _server.Publish([Peer]);
        await ReadFrameAsync(first, "snapshot");
        using var second = await SubscribeAsync();
        var current = await ReadFrameAsync(second, "snapshot");
        AssertPlayer(Peer, Assert.Single(current.GetProperty("players").EnumerateArray()));

        await first.CloseAsync(WebSocketCloseStatus.NormalClosure, null, Cancel);
        Assert.Equal(1, _server.ClientCount);
        await second.CloseAsync(WebSocketCloseStatus.NormalClosure, null, Cancel);
        Assert.Equal(0, _server.ClientCount);
        _server.Publish([Peer]);
        using var next = await SubscribeAsync();
        Assert.True(_server.NeedsSnapshot);
        _server.Publish([]);
        var fresh = await ReadFrameAsync(next, "snapshot");
        Assert.Empty(fresh.GetProperty("players").EnumerateArray());
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("{\"type\":\"auth\",\"token\":null}")]
    [InlineData("{\"type\":\"auth\",\"token\":\"wrong\"}")]
    [InlineData("{\"type\":\"auth\",\"token\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}")]
    [InlineData("{\"type\":\"auth\",\"token\":\"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB\"}")]
    [InlineData("{\"type\":\"subscribe\",\"token\":\"$token\"}")]
    [InlineData("{\"type\":\"auth\",\"token\":\"wrong\",\"token\":\"$token\"}")]
    [InlineData("{\"type\":\"auth\",\"token\":\"$token\",\"command\":\"mute\"}")]
    public async Task RejectedClientsSeeOnlyACloseEvenWithLivePlayers(string message)
    {
        using var owner = await SubscribeAsync();
        _server.Publish([Peer]);
        await ReadFrameAsync(owner, "snapshot");
        using var rejected = await ConnectAsync();
        await SendAsync(rejected, message.Replace("$token", Token));
        await AssertClosedAsync(rejected, WebSocketCloseStatus.PolicyViolation);
        Assert.Equal(1, _server.ClientCount);
    }

    [Fact]
    public async Task AuthenticationBoundsApplyAcrossFragmentsAndCommandsAreNeverAccepted()
    {
        using var binary = await ConnectAsync();
        await binary.SendAsync(Encoding.UTF8.GetBytes(Auth).AsMemory(), WebSocketMessageType.Binary, true, Cancel);
        await AssertClosedAsync(binary, WebSocketCloseStatus.InvalidMessageType);

        using var oversized = await ConnectAsync();
        await SendAsync(oversized, new string(' ', 513 - Auth.Length), end: false);
        await SendAsync(oversized, Auth);
        await AssertClosedAsync(oversized, WebSocketCloseStatus.MessageTooBig);

        using var valid = await ConnectAsync();
        await SendAsync(valid, Auth.PadRight(512));
        await WaitForClientsAsync(1);
        _server.Publish([]);
        await ReadFrameAsync(valid, "snapshot");
        await SendAsync(valid, "{\"type\":\"mute\"}");
        await AssertClosedAsync(valid, WebSocketCloseStatus.PolicyViolation);
        Assert.Equal(0, _server.ClientCount);
    }

    [Fact]
    public async Task OverlayIsStaticAndCannotBeCachedOrFramed()
    {
        using var owner = await SubscribeAsync();
        _server.Publish([Peer]);
        var response = await HttpAsync($"GET /overlay HTTP/1.1\r\nHost: {Authority}\r\nOrigin: http://{Authority}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 200 ", response);
        Assert.Contains("Content-Type: text/html", response, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cache-Control: no-store", response, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("X-Content-Type-Options: nosniff", response, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("X-Frame-Options: DENY", response, StringComparison.OrdinalIgnoreCase);
        var policy = Assert.Single(response.Split("\r\n"), line => line.StartsWith("Content-Security-Policy:", StringComparison.OrdinalIgnoreCase));
        var rules = policy[(policy.IndexOf(':') + 1)..].Split(';', StringSplitOptions.TrimEntries);
        Assert.Contains("default-src 'none'", rules);
        Assert.Contains("script-src 'unsafe-inline'", rules);
        Assert.Contains("style-src 'unsafe-inline'", rules);
        Assert.Contains($"connect-src ws://{Authority}", rules);
        Assert.Contains("frame-ancestors 'none'", rules);
        Assert.Contains("<html", response, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("</html>", response.TrimEnd(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Token, response);
        Assert.DoesNotContain(Peer.Name, response);
        Assert.Equal(1, _server.ClientCount);
    }

    [Theory]
    [InlineData("/", "localhost:1234", "")]
    [InlineData("/", "$host", "Origin: null\r\n")]
    [InlineData("/", "$host", "Origin: https://$host\r\n")]
    [InlineData("/", "$host", "Origin: http://$host.example.com\r\n")]
    [InlineData("/", "$host", "Origin: http://$host\r\norigin: http://$host\r\n")]
    [InlineData("/", "$host", "hOst: $host\r\n")]
    [InlineData("/", "$host", " Origin: http://$host\r\n")]
    [InlineData("/", "$host", "Content-Length: 1\r\n")]
    [InlineData("/", "$host", "Transfer-Encoding: chunked\r\n")]
    [InlineData("/?token=secret", "$host", "")]
    [InlineData("/other", "$host", "")]
    [InlineData("/overlay", "$host", "")]
    public async Task InvalidUpgradeNeverSwitchesProtocols(string path, string host, string extra)
    {
        var request = $"GET {path} HTTP/1.1\r\nHost: {host}\r\n{extra}{Upgrade}\r\n".Replace("$host", Authority);
        Assert.StartsWith("HTTP/1.1 400 ", await HttpAsync(request));
        Assert.Equal(0, _server.ClientCount);
    }

    [Fact]
    public async Task OnlyExactOverlayAndWellFormedBoundedUpgradesAreServed()
    {
        string request = $"GET / HTTP/1.1\r\nHost: {Authority}\r\n";
        Assert.StartsWith("HTTP/1.1 400 ", await HttpAsync(request + "\r\n"));
        Assert.StartsWith("HTTP/1.1 400 ", await HttpAsync(request + Upgrade.Replace("13\r\n", "12\r\n") + "\r\n"));
        Assert.StartsWith("HTTP/1.1 400 ", await HttpAsync(request + Upgrade.Replace("dGhl", "!!!=") + "\r\n"));
        Assert.StartsWith("HTTP/1.1 400 ", await HttpAsync((request + "X-Padding: ").PadRight(8192, 'x')));
        Assert.StartsWith("HTTP/1.1 400 ", await HttpAsync($"GET /overlay?token=secret HTTP/1.1\r\nHost: {Authority}\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 400 ", await HttpAsync($"GET /overlay HTTP/1.1\r\nHost: {Authority}\r\nOrigin: null\r\n\r\n"));
    }

    [Fact]
    public async Task PendingClientsShareTheLimitAndDoNotBlockAnAuthenticatedClient()
    {
        using var owner = await SubscribeAsync();
        var pending = new List<ClientWebSocket>();
        try
        {
            for (int i = 0; i < 7; i++) pending.Add(await ConnectAsync());
            using var excess = new TcpClient();
            await excess.ConnectAsync(IPAddress.Loopback, _server.Port, Cancel);
            Assert.Equal(0, await excess.GetStream().ReadAsync(new byte[1], Cancel));
            Assert.Equal(1, _server.ClientCount);
            _server.Publish([Local]);
            var frame = await ReadFrameAsync(owner, "snapshot");
            AssertPlayer(Local, Assert.Single(frame.GetProperty("players").EnumerateArray()));
        }
        finally
        {
            foreach (var socket in pending) socket.Dispose();
        }
    }

    [Fact]
    public async Task StalledHeadersAndAuthenticationExpireWithoutSendingAnyStatus()
    {
        using var pending = new TcpClient();
        await pending.ConnectAsync(IPAddress.Loopback, _server.Port, Cancel);
        await pending.GetStream().WriteAsync("GET / HTTP/1.1\r\n"u8.ToArray(), Cancel);
        using var socket = await ConnectAsync();
        Assert.Equal(0, await pending.GetStream().ReadAsync(new byte[1], Cancel));
        await AssertDisconnectedAsync(socket);
        Assert.Equal(0, _server.ClientCount);
    }

    [Fact]
    public async Task AStalledReaderDoesNotBlockTheOtherAndEachDeltaAppliesToItsLastFrame()
    {
        using var slow = await SubscribeAsync();
        using var fast = await SubscribeAsync();
        _server.Publish([Local]);
        await ReadFrameAsync(fast, "snapshot");
        await ReadFrameAsync(slow, "snapshot");
        for (int i = 0; i < 1024; i++) _server.Publish([Peer with { Id = i.ToString() }]);
        _server.Publish([Peer]);

        foreach (var socket in new[] { fast, slow })
        {
            var last = Local.Id;
            while (last != Peer.Id)
            {
                var delta = await ReadFrameAsync(socket, "delta");
                Assert.Equal(last, Assert.Single(delta.GetProperty("removed").EnumerateArray()).GetString());
                last = Assert.Single(delta.GetProperty("players").EnumerateArray()).GetProperty("id").GetString();
            }
        }
    }

    [Fact]
    public async Task CollisionDoesNotReplaceTheListenerAndDisposalClosesPendingAndActiveClients()
    {
        Assert.True(_server.IsRunning);
        Assert.Throws<SocketException>(() => { using var other = new VoiceStatusServer(Token, _server.Port); });
        using var owner = await SubscribeAsync();
        using var pending = await ConnectAsync();
        _server.Dispose();
        _server.Dispose();
        Assert.False(_server.IsRunning);
        Assert.False(_server.NeedsSnapshot);
        Assert.Equal(0, _server.ClientCount);
        await AssertDisconnectedAsync(owner);
        await AssertDisconnectedAsync(pending);
    }

    private async Task<string> HttpAsync(string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _server.Port, Cancel);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), Cancel);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(Cancel);
    }

    private async Task<ClientWebSocket> ConnectAsync(string? origin = null)
    {
        var socket = new ClientWebSocket();
        socket.Options.Proxy = null;
        if (origin != null) socket.Options.SetRequestHeader("Origin", origin);
        await socket.ConnectAsync(new Uri($"ws://{Authority}/"), Cancel);
        return socket;
    }

    private async Task<ClientWebSocket> SubscribeAsync()
    {
        int count = _server.ClientCount;
        var socket = await ConnectAsync();
        await SendAsync(socket, Auth);
        await WaitForClientsAsync(count + 1);
        return socket;
    }

    private async Task WaitForClientsAsync(int count)
    {
        while (_server.ClientCount != count) await Task.Delay(5, Cancel);
    }

    private ValueTask SendAsync(WebSocket socket, string message, bool end = true) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message).AsMemory(), WebSocketMessageType.Text, end, Cancel);

    private async Task AssertClosedAsync(WebSocket socket, WebSocketCloseStatus expected)
    {
        var result = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[1]), Cancel);
        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal(expected, result.CloseStatus);
    }

    private Task AssertDisconnectedAsync(WebSocket socket) =>
        Assert.ThrowsAsync<WebSocketException>(() => socket.ReceiveAsync(new ArraySegment<byte>(new byte[1]), Cancel));

    private async Task<JsonElement> ReadFrameAsync(WebSocket socket, string type)
    {
        var data = new byte[4096];
        int size = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(data.AsMemory(size), Cancel);
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            size += result.Count;
            if (result.EndOfMessage) break;
            Assert.True(size < data.Length);
        }
        var frame = JsonSerializer.Deserialize<JsonElement>(data.AsSpan(0, size));
        Assert.Equal(type, frame.GetProperty("type").GetString());
        Assert.Equal(1, frame.GetProperty("version").GetInt32());
        return frame;
    }

    private static void AssertPlayer(VoiceStatusPlayer expected, JsonElement player)
    {
        Assert.Equal(new[] { "audible", "deafened", "id", "level", "local", "muted", "name", "speaking" },
            player.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(expected.Id, player.GetProperty("id").GetString());
        Assert.Equal(expected.Name, player.GetProperty("name").GetString());
        Assert.Equal(expected.Local, player.GetProperty("local").GetBoolean());
        Assert.Equal(expected.Muted, player.GetProperty("muted").Deserialize<bool?>());
        Assert.Equal(expected.Deafened, player.GetProperty("deafened").Deserialize<bool?>());
        Assert.Equal(expected.Speaking, player.GetProperty("speaking").GetBoolean());
        Assert.Equal(expected.Level, player.GetProperty("level").GetSingle());
        Assert.Equal(expected.Audible, player.GetProperty("audible").GetBoolean());
    }
}
