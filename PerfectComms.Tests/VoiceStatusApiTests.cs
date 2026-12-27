using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using VoiceChatPlugin;
using VoiceChatPlugin.VoiceChat;
using Xunit;

public sealed class VoiceStatusApiTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();
    private readonly CancellationTokenSource _deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private CancellationToken Cancel => _deadline.Token;
    private ConfigFile Config() => new(Path.Combine(_folder.FullName, "settings.cfg"), false,
        new BepInPlugin(VoiceChatPluginMain.Id, "Perfect Comms", VoiceChatPluginMain.Version));

    public VoiceStatusApiTests() => _deadline.CancelAfter(TimeSpan.FromSeconds(10));

    public void Dispose()
    {
        _deadline.Dispose();
        _folder.Delete(true);
    }

    [Fact]
    public async Task SharingIsIndependentAndTokenRotationRevokesOpenSocketsAndOldCredentials()
    {
        var config = Config();
        using var api = new VoiceStatusApi(config, 0);
        api.Configure();
        Assert.False(api.Running);
        Assert.False(api.Share.Value);
        api.Share.Value = true;
        api.Configure();
        Assert.False(api.Running);
        api.Share.Value = false;
        api.Token.Value = "invalid";
        api.Enabled.Value = true;
        api.Configure();
        Assert.True(api.Running);
        Assert.False(api.Share.Value);
        var token = api.Token.Value;
        var overlay = new Uri(api.OverlayUrl);
        Assert.Equal("#" + token, overlay.Fragment);
        Assert.Equal("/overlay", overlay.PathAndQuery);
        Assert.Equal(new Uri(api.Address).Port, overlay.Port);
        Assert.DoesNotContain(token, api.Address);
        config.Save();
        using var saved = new VoiceStatusApi(Config(), 0);
        Assert.Equal(token, saved.Token.Value);
        Assert.True(saved.Enabled.Value);
        Assert.False(saved.Share.Value);

        using var owner = await Login(api, token);
        while (api.ClientCount == 0) await Task.Delay(5, Cancel);
        api.Tick(null);
        var buffer = new byte[1024];
        var initial = await owner.ReceiveAsync(buffer.AsMemory(), Cancel);
        var snapshot = JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, initial.Count));
        Assert.Equal("snapshot", snapshot.GetProperty("type").GetString());
        Assert.Empty(snapshot.GetProperty("players").EnumerateArray());
        api.ReplaceToken();
        api.Configure();
        Assert.True(api.Running);
        Assert.NotEqual(token, api.Token.Value);
        await Assert.ThrowsAsync<WebSocketException>(() => owner.ReceiveAsync(new ArraySegment<byte>(buffer), Cancel));
        using var rejected = await Login(api, token);
        var response = await rejected.ReceiveAsync(new ArraySegment<byte>(buffer), Cancel);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, response.CloseStatus);
        Assert.Equal(0, api.ClientCount);
        using var accepted = await Login(api, api.Token.Value);
        while (api.ClientCount == 0) await Task.Delay(5, Cancel);
        api.Enabled.Value = false;
        api.Configure();
        Assert.False(api.Running);
        await Assert.ThrowsAsync<WebSocketException>(() => accepted.ReceiveAsync(new ArraySegment<byte>(buffer), Cancel));
    }

    [Fact]
    public void BindFailureDoesNotDisplaceAnotherListenerAndRetryRecovers()
    {
        using var busy = new VoiceStatusServer(new string('C', 64), 0);
        using var api = new VoiceStatusApi(Config(), busy.Port);
        api.Enabled.Value = true;
        api.Configure();
        Assert.False(api.Running);
        Assert.True(busy.IsRunning);
        busy.Dispose();
        api.Configure();
        Assert.True(api.Running);
    }

    private async Task<ClientWebSocket> Login(VoiceStatusApi api, string token)
    {
        var socket = new ClientWebSocket();
        socket.Options.Proxy = null;
        await socket.ConnectAsync(new Uri(api.Address), Cancel);
        await socket.SendAsync(Encoding.UTF8.GetBytes($"{{\"type\":\"auth\",\"token\":\"{token}\"}}").AsMemory(),
            WebSocketMessageType.Text, true, Cancel);
        return socket;
    }
}
