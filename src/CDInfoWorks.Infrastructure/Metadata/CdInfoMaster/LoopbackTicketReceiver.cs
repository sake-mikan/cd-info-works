using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CDInfoWorks.Infrastructure.Metadata.CdInfoMaster;

/// <summary>
/// Waits on 127.0.0.1 for the verification page to hand back a submission ticket:
/// <c>GET /callback?ticket=…&amp;nonce=…</c>. Only a request carrying the expected nonce and a well-formed ticket completes it.
/// </summary>
public sealed class LoopbackTicketReceiver : IDisposable
{
    private const int MaximumRequestBytes = 8 * 1024;
    private const int MaximumConnections = 8;
    private readonly SemaphoreSlim connections = new(MaximumConnections);
    private readonly TcpListener listener;
    private readonly byte[] nonce;
    private readonly string successPage;

    public LoopbackTicketReceiver(string nonce, string successPage)
    {
        this.nonce = Encoding.ASCII.GetBytes(nonce);
        this.successPage = successPage;
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public int Port { get; }

    /// <summary>Returns the ticket, or throws <see cref="OperationCanceledException"/> when cancelled.</summary>
    public async Task<string> WaitAsync(CancellationToken cancellationToken)
    {
        using var stop = cancellationToken.Register(listener.Stop);
        var found = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        while (true)
        {
            // Connections are served side by side, so an idle one (a browser's preconnect) cannot hold up the real callback.
            var accept = listener.AcceptTcpClientAsync(cancellationToken).AsTask();
            if (await Task.WhenAny(accept, found.Task).ConfigureAwait(false) == found.Task)
            {
                // A connection accepted at the same moment is closed rather than left open.
                _ = accept.ContinueWith(static t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return await found.Task.ConfigureAwait(false);
            }
            TcpClient client;
            try { client = await accept.ConfigureAwait(false); }
            catch (SocketException) when (!cancellationToken.IsCancellationRequested)
            {
                continue; // One connection reset before it was accepted; keep waiting for the callback.
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            if (!connections.Wait(0))
            {
                client.Dispose(); // Too many at once: drop the extra connection.
                continue;
            }
            _ = ServeAsync(client, found, cancellationToken);
        }
    }

    private async Task ServeAsync(TcpClient client, TaskCompletionSource<string> found, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                if (await HandleAsync(client, cancellationToken).ConfigureAwait(false) is { } ticket) found.TrySetResult(ticket);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            finally { connections.Release(); }
        }
    }

    /// <summary>Keeps a task that is no longer awaited from surfacing as an unobserved exception.</summary>
    public static void Observe(Task task) =>
        task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private async Task<string?> HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var stream = client.GetStream();
            var target = await ReadRequestTargetAsync(stream, timeout.Token).ConfigureAwait(false);
            var ticket = target is null ? null : TicketFrom(target);
            if (ticket is null)
            {
                await WriteAsync(stream, "400 Bad Request", "Bad request.", timeout.Token).ConfigureAwait(false);
                return null;
            }
            await WriteAsync(stream, "200 OK", successPage, timeout.Token).ConfigureAwait(false);
            return ticket;
        }
        catch (Exception ex) when (ex is IOException or SocketException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal string? TicketFrom(string target)
    {
        if (!target.StartsWith("/callback?", StringComparison.Ordinal)) return null;
        string? ticket = null, received = null;
        foreach (var part in target["/callback?".Length..].Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2) continue;
            var value = Uri.UnescapeDataString(pair[1]);
            if (pair[0] == "ticket") ticket = ticket is null ? value : "";
            else if (pair[0] == "nonce") received = received is null ? value : "";
        }
        if (received is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(received), nonce)) return null;
        return CdInfoMasterSubmission.ValidTicket(ticket) ? ticket : null;
    }

    private static async Task<string?> ReadRequestTargetAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[MaximumRequestBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
            if (read == 0) break;
            length += read;
            var text = Encoding.ASCII.GetString(buffer, 0, length);
            var end = text.IndexOf("\r\n", StringComparison.Ordinal);
            if (end < 0) continue;
            var parts = text[..end].Split(' ');
            return parts.Length == 3 && parts[0] == "GET" && parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal) ? parts[1] : null;
        }
        return null;
    }

    private static async Task WriteAsync(NetworkStream stream, string status, string html, CancellationToken token)
    {
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
            "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, token).ConfigureAwait(false);
        await stream.WriteAsync(body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public void Dispose() => listener.Stop();
}
