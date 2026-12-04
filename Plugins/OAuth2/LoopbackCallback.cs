using System.Net;
using System.Net.Sockets;
using System.Text;

namespace EventGhostDotNet.Plugins.OAuth2;

internal sealed class LoopbackCallback : IAsyncDisposable
{
    private readonly TcpListener _listener;

    private LoopbackCallback(TcpListener listener)
    {
        _listener = listener;
        _listener.Start();
    }

    public Uri RedirectUri { get; private set; } = null!;

    public static LoopbackCallback Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        var callback = new LoopbackCallback(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        callback.RedirectUri = new Uri($"http://127.0.0.1:{port}/oauth2/callback");
        return callback;
    }

    public async Task<IReadOnlyDictionary<string, string>> WaitForCallbackAsync(
        CancellationToken cancellationToken)
    {
        using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        var request = await ReadHeadersAsync(stream, cancellationToken);
        var firstLine = request.Split("\r\n", StringSplitOptions.None)[0];
        var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "GET")
            throw new InvalidOperationException("Le callback OAuth2 doit utiliser GET.");

        var target = new Uri(RedirectUri, parts[1]);
        if (target.AbsolutePath != RedirectUri.AbsolutePath)
            throw new InvalidOperationException("Le chemin du callback OAuth2 est invalide.");

        var values = QueryValues(target.Query);
        var message = values.ContainsKey("error")
            ? "Authentification OAuth2 refusée."
            : "Authentification OAuth2 reçue. Vous pouvez fermer cette page.";
        var body = Encoding.UTF8.GetBytes(
            $"<!doctype html><meta charset=\"utf-8\"><title>EventGhost</title><p>{message}</p>");
        var response = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(response, cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        return values;
    }

    public ValueTask DisposeAsync()
    {
        _listener.Stop();
        return ValueTask.CompletedTask;
    }

    private static async Task<string> ReadHeadersAsync(
        NetworkStream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        while (buffer.Length < 16_384)
        {
            var count = await stream.ReadAsync(chunk, cancellationToken);
            if (count == 0)
                break;
            buffer.Write(chunk, 0, count);
            var request = Encoding.ASCII.GetString(buffer.ToArray());
            if (request.Contains("\r\n\r\n", StringComparison.Ordinal))
                return request;
        }
        throw new InvalidOperationException("La requête du callback OAuth2 est invalide ou trop grande.");
    }

    private static IReadOnlyDictionary<string, string> QueryValues(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            result[Uri.UnescapeDataString(parts[0].Replace("+", " "))] =
                parts.Length == 2 ? Uri.UnescapeDataString(parts[1].Replace("+", " ")) : string.Empty;
        }
        return result;
    }
}
