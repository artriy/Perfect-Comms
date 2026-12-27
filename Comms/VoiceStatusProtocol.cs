using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoiceChatPlugin.VoiceChat;

internal static class VoiceStatusProtocol
{
    private const int MaxHeaderBytes = 8192;
    private const int MaxAuthBytes = 512;
    private const string Overlay = "VoiceChatPlugin.Resources.VoiceStatusOverlay.html";
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private static readonly byte[] BadRequest = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static async Task<bool> UpgradeAsync(Stream stream, int port, CancellationToken cancellationToken)
    {
        var authority = $"127.0.0.1:{port}";
        var request = await ReadRequestAsync(stream, cancellationToken).ConfigureAwait(false);
        if (request == null || !TryParseRequest(request, authority, out var key))
        {
            await stream.WriteAsync(BadRequest, cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (key == null)
        {
            using var page = typeof(VoiceStatusProtocol).Assembly.GetManifestResourceStream(Overlay)
                ?? throw new FileNotFoundException(Overlay);
            var headers = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\n" +
                "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\n" +
                "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; " +
                $"connect-src ws://{authority}; frame-ancestors 'none'; base-uri 'none'; form-action 'none'\r\n" +
                $"Content-Length: {page.Length}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cancellationToken).ConfigureAwait(false);
            await page.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
            return false;
        }

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WebSocketGuid)));
        var upgrade = "HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(upgrade), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static async Task<string?> ReadRequestAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxHeaderBytes];
        int count = 0;
        while (count < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(count), cancellationToken).ConfigureAwait(false);
            if (read == 0) return null;
            int start = Math.Max(0, count - 3);
            count += read;
            int end = buffer.AsSpan(start, count - start).IndexOf("\r\n\r\n"u8);
            if (end < 0) continue;
            if (start + end + 4 != count) return null;
            for (int i = 0; i < count; i++)
                if (buffer[i] is not (9 or 10 or 13 or >= 32 and <= 126)) return null;
            return Encoding.ASCII.GetString(buffer, 0, count - 4);
        }
        return null;
    }

    private static bool TryParseRequest(string request, string authority, out string? key)
    {
        key = null;
        var lines = request.Split("\r\n");
        if (lines[0] is not ("GET / HTTP/1.1" or "GET /overlay HTTP/1.1")) return false;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            int colon = line.IndexOf(':');
            if (colon <= 0 || line.AsSpan().IndexOfAny('\r', '\n') >= 0) return false;
            string name = line[..colon];
            foreach (char ch in name)
                if (ch is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9') && !"!#$%&'*+-.^_`|~".Contains(ch))
                    return false;
            if (!headers.TryAdd(name, line[(colon + 1)..].Trim())) return false;
        }

        if (headers.GetValueOrDefault("Host") != authority ||
            headers.TryGetValue("Origin", out var origin) && origin != "http://" + authority ||
            headers.ContainsKey("Transfer-Encoding") || headers.ContainsKey("Expect") ||
            headers.TryGetValue("Content-Length", out var length) && length != "0") return false;

        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        headers.TryGetValue("Connection", out var connection);
        if (lines[0] == "GET /overlay HTTP/1.1")
        {
            foreach (var name in headers.Keys)
                if (name.StartsWith("Sec-WebSocket-", ignoreCase) || name.Equals("Upgrade", ignoreCase)) return false;
            return connection == null || connection.Equals("keep-alive", ignoreCase) || connection.Equals("close", ignoreCase);
        }

        if (connection == null || !string.Equals(headers.GetValueOrDefault("Upgrade"), "websocket", ignoreCase) ||
            headers.GetValueOrDefault("Sec-WebSocket-Version") != "13" || headers.ContainsKey("Sec-WebSocket-Protocol") ||
            !headers.TryGetValue("Sec-WebSocket-Key", out key) || key.Length != 24) return false;
        bool upgrade = false, keepAlive = false;
        foreach (string part in connection.Split(','))
        {
            string value = part.Trim();
            if (!upgrade && value.Equals("upgrade", ignoreCase)) upgrade = true;
            else if (!keepAlive && value.Equals("keep-alive", ignoreCase)) keepAlive = true;
            else return false;
        }
        Span<byte> nonce = stackalloc byte[16];
        return upgrade && Convert.TryFromBase64String(key, nonce, out int written) && written == nonce.Length &&
            Convert.ToBase64String(nonce) == key;
    }

    internal static async Task<WebSocketCloseStatus?> AuthenticateAsync(WebSocket socket, string token, CancellationToken cancellationToken)
    {
        var data = new byte[MaxAuthBytes + 1];
        int count = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(data.AsMemory(count), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return WebSocketCloseStatus.NormalClosure;
            if (result.MessageType != WebSocketMessageType.Text) return WebSocketCloseStatus.InvalidMessageType;
            count += result.Count;
            if (count > MaxAuthBytes) return WebSocketCloseStatus.MessageTooBig;
            if (result.EndOfMessage) break;
        }
        return IsAuthenticated(data.AsMemory(0, count), token) ? null : WebSocketCloseStatus.PolicyViolation;
    }

    private static bool IsAuthenticated(ReadOnlyMemory<byte> message, string token)
    {
        try
        {
            using var json = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 1 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return false;
            bool auth = false;
            string? supplied = null;
            foreach (var field in json.RootElement.EnumerateObject())
            {
                if (field.Value.ValueKind != JsonValueKind.String) return false;
                if (!auth && field.NameEquals("type") && field.Value.ValueEquals("auth")) auth = true;
                else if (supplied == null && field.NameEquals("token")) supplied = field.Value.GetString();
                else return false;
            }
            return auth && supplied != null && CryptographicOperations.FixedTimeEquals(
                MemoryMarshal.AsBytes(token.AsSpan()), MemoryMarshal.AsBytes(supplied.AsSpan()));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    internal sealed class Frames
    {
        private readonly Dictionary<string, VoiceStatusPlayer> _previous = new(StringComparer.Ordinal);
        private readonly List<VoiceStatusPlayer> _changed = new();
        private VoiceStatusPlayer[]? _sent;

        internal byte[]? Serialize(VoiceStatusPlayer[] players)
        {
            if (_sent == null)
            {
                _sent = players;
                return JsonSerializer.SerializeToUtf8Bytes(new { type = "snapshot", version = 1, players }, JsonOptions);
            }

            foreach (var player in _sent) _previous.Add(player.Id, player);
            foreach (var player in players)
                if (!_previous.Remove(player.Id, out var old) || old != player) _changed.Add(player);
            if (_changed.Count == 0 && _previous.Count == 0)
            {
                _previous.Clear();
                return null;
            }

            var message = JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "delta",
                version = 1,
                players = _changed,
                removed = _previous.Keys,
            }, JsonOptions);
            _previous.Clear();
            _changed.Clear();
            _sent = players;
            return message;
        }
    }
}
