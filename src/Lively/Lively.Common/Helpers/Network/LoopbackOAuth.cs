using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lively.Common.Helpers.Network
{
    /// <summary>
    /// Sign-in for web wallpapers (opt-in, "--oauth" in LivelyInfo.json): opens a sign-in page in the user's browser and
    /// catches the redirect back to http://127.0.0.1:&lt;port&gt;&lt;path&gt; (the loopback redirect OAuth providers allow
    /// for desktop apps, e.g. Spotify with PKCE). The page does the rest of the OAuth flow itself.
    /// </summary>
    public static class LoopbackOAuth
    {
        private static readonly object gate = new object();
        private static CancellationTokenSource current;

        /// <summary>
        /// Opens <paramref name="authorizeUrl"/> in the default browser and waits for the browser to come back to
        /// http://127.0.0.1:port/path. Returns the path and query of that request (e.g. "/callback?code=...&amp;state=...").
        /// A new sign-in cancels one still waiting.
        /// </summary>
        public static async Task<string> SignInAsync(string authorizeUrl, int port, string path, TimeSpan timeout)
        {
            if (!Uri.TryCreate(authorizeUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new ArgumentException("Sign-in URL must be https.");
            if (port < 1024 || port > 65535)
                throw new ArgumentException("Port must be between 1024 and 65535.");
            if (string.IsNullOrEmpty(path) || path[0] != '/' || path.IndexOfAny(new[] { '?', '#', ' ' }) >= 0)
                throw new ArgumentException("Invalid redirect path.");

            CancellationTokenSource cts;
            lock (gate)
            {
                current?.Cancel();
                cts = current = new CancellationTokenSource(timeout);
            }

            // A sign-in that was just cancelled may still hold the port for a moment.
            var listener = new TcpListener(IPAddress.Loopback, port);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    listener.Start();
                    break;
                }
                catch (SocketException ex)
                {
                    if (attempt >= 20)
                        throw new InvalidOperationException($"Port {port} is in use.", ex);
                    await Task.Delay(100).ConfigureAwait(false);
                }
            }

            var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                using (cts.Token.Register(() => result.TrySetException(new OperationCanceledException("Sign-in was cancelled or timed out."))))
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });

                    // Browsers open spare connections that may never send anything, so every connection is served on its own.
                    _ = Task.Run(async () =>
                    {
                        while (!result.Task.IsCompleted)
                        {
                            TcpClient client;
                            try
                            {
                                client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                            }
                            catch
                            {
                                return; // listener stopped
                            }
                            _ = HandleAsync(client, path, result);
                        }
                    });
                    return await result.Task.ConfigureAwait(false);
                }
            }
            finally
            {
                listener.Stop();
                lock (gate)
                {
                    if (current == cts)
                        current = null;
                }
                cts.Dispose();
            }
        }

        private static async Task HandleAsync(TcpClient client, string path, TaskCompletionSource<string> result)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var read = ReadRequestTargetAsync(stream);
                    if (await Task.WhenAny(read, Task.Delay(10000)).ConfigureAwait(false) != read)
                        return;
                    var target = await read.ConfigureAwait(false);
                    var match = target != null && (target == path || target.StartsWith(path + "?", StringComparison.Ordinal));
                    await RespondAsync(stream, match).ConfigureAwait(false);
                    if (match)
                        result.TrySetResult(target);
                    // Anything else (favicon, a stray request) is answered and ignored.
                }
                catch
                {
                    // A broken connection doesn't end the sign-in.
                }
            }
        }

        // Request line only: "GET /callback?code=... HTTP/1.1"
        private static async Task<string> ReadRequestTargetAsync(NetworkStream stream)
        {
            var buffer = new byte[8192];
            int read = 0;
            while (read < buffer.Length)
            {
                var n = await stream.ReadAsync(buffer, read, buffer.Length - read).ConfigureAwait(false);
                if (n <= 0)
                    break;
                read += n;
                if (Encoding.ASCII.GetString(buffer, 0, read).Contains("\r\n"))
                    break;
            }
            var text = Encoding.ASCII.GetString(buffer, 0, read);
            var end = text.IndexOf("\r\n", StringComparison.Ordinal);
            var parts = (end >= 0 ? text.Substring(0, end) : text).Split(' ');
            return parts.Length >= 2 && parts[0] == "GET" ? parts[1] : null;
        }

        private static async Task RespondAsync(NetworkStream stream, bool done)
        {
            var body = done
                ? "<!doctype html><meta charset=utf-8><title>Lively</title><body style=\"font:16px Segoe UI,sans-serif;background:#111;color:#eee;display:grid;place-items:center;height:90vh\"><div>Signed in. You can close this tab.</div>"
                : "";
            var status = done ? "200 OK" : "404 Not Found";
            var bytes = Encoding.UTF8.GetBytes(body);
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
            await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }
    }
}
