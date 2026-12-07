using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BimyRevit.Tests;

/// <summary>What one request looked like on the wire.</summary>
internal sealed record CapturedRequest(string Method, string Target, IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
}

/// <summary>What to answer with.</summary>
internal sealed class FakeReply
{
    public int Status { get; init; } = 200;
    public string Reason { get; init; } = "OK";
    public string? ContentType { get; init; } = "application/json";
    public byte[] Body { get; init; } = Array.Empty<byte>();
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Announce a longer body than is sent and hang up — a dropped transfer,
    /// which is the failure the .part file exists for.
    /// </summary>
    public bool TruncateBody { get; init; }

    public static FakeReply Json(string body, int status = 200, string reason = "OK")
        => new() { Status = status, Reason = reason, Body = Encoding.UTF8.GetBytes(body) };

    public static FakeReply Text(string body, string contentType = "text/plain")
        => new() { ContentType = contentType, Body = Encoding.UTF8.GetBytes(body) };

    public static FakeReply NotModified()
        => new() { Status = 304, Reason = "Not Modified", ContentType = null };

    public FakeReply With(string header, string value)
    {
        Headers[header] = value;
        return this;
    }
}

/// <summary>
/// A real HTTP server on loopback, spoken to over a real socket.
///
/// The alternative — swapping <see cref="BimyRevit.Services.JsonFetcher"/>'s
/// HttpClient for a stub handler — would need a seam in shipping code and would
/// still not exercise what actually breaks pulls: conditional requests,
/// bodiless 304s, header decoding, and a transfer that dies halfway through.
/// Written on TcpListener rather than HttpListener because the latter needs a
/// URL ACL (so, an admin prompt) on Windows.
/// </summary>
internal sealed class FakeHttpServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<CapturedRequest, FakeReply> _handler;
    private readonly Task _loop;
    private readonly ConcurrentQueue<CapturedRequest> _requests = new();

    public FakeHttpServer(Func<CapturedRequest, FakeReply> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        BaseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _loop = Task.Run(AcceptLoop);
    }

    /// <summary>Always answers the same thing.</summary>
    public static FakeHttpServer Always(FakeReply reply) => new(_ => reply);

    public string BaseUrl { get; }

    public string Url(string path) => BaseUrl + path;

    /// <summary>Every request received so far, in order.</summary>
    public IReadOnlyList<CapturedRequest> Requests => _requests.ToArray();

    public CapturedRequest LastRequest => _requests.Last();

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { return; }

            // Serve connections one at a time: the add-in never pipelines, and
            // sequential handling keeps the captured order meaningful.
            try { await Serve(client); }
            catch { /* a client that hung up mid-exchange is the test's business, not ours */ }
            finally { client.Dispose(); }
        }
    }

    private async Task Serve(TcpClient client)
    {
        using var stream = client.GetStream();
        var request = await ReadRequest(stream);
        if (request is null) return;
        _requests.Enqueue(request);

        var reply = _handler(request);
        var head = new StringBuilder();
        head.Append($"HTTP/1.1 {reply.Status} {reply.Reason}\r\n");
        foreach (var (name, value) in reply.Headers)
            head.Append($"{name}: {value}\r\n");
        if (reply.ContentType is not null)
            head.Append($"Content-Type: {reply.ContentType}\r\n");
        // 304 carries no body by definition; announcing a length would make
        // the client wait for bytes that never come.
        if (reply.Status != 304)
            head.Append($"Content-Length: {(reply.TruncateBody ? reply.Body.Length + 1024 : reply.Body.Length)}\r\n");
        head.Append("Connection: close\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()));
        if (reply.Status != 304 && reply.Body.Length > 0)
            await stream.WriteAsync(reply.Body);
        await stream.FlushAsync();

        if (reply.TruncateBody)
        {
            // Hang up with the promised bytes still owing.
            client.Client.Shutdown(SocketShutdown.Both);
            return;
        }
        client.Client.Shutdown(SocketShutdown.Send);
    }

    private static async Task<CapturedRequest?> ReadRequest(NetworkStream stream)
    {
        var buffer = new byte[8192];
        var text = new StringBuilder();
        while (!text.ToString().Contains("\r\n\r\n"))
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0) return null;
            text.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        var lines = text.ToString().Split("\r\n");
        var start = lines[0].Split(' ');
        if (start.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0) break;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        return new CapturedRequest(start[0], start[1], headers);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try { await _loop; } catch { /* stopping */ }
        _stop.Dispose();
    }
}
