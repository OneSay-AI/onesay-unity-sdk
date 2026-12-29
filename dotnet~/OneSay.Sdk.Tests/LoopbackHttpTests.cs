#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Tests
{
    internal static class LoopbackHttpTests
    {
        public static void Register(TestSuiteRunner runner)
        {
            runner.AddAsync("LoopbackHttp.RealTcpServerJson204RedirectAndCaps", TestRealLoopbackServer);
            runner.AddAsync("LoopbackHttp.SchemeAndCustomHandlerRedirectGuards", TestSchemeAndHandlerGuards);
            runner.AddAsync("LoopbackHttp.SlowBodyTimeoutAndCancellationNoDeadlock", TestSlowBodyTimeoutAndCancel);
        }

        private static async Task TestRealLoopbackServer()
        {
            using (var server = new RawLoopbackHttpServer())
            {
                string baseUrl = server.BaseUrl;
                OneSayEnvironment env = OneSayEnvironment.Custom(baseUrl);

                using (var transport = new OneSayHttpClientTransport())
                using (var client = new OneSayControlClient(
                    environment: env,
                    bearerToken: "short_lived_loopback_token",
                    transport: transport))
                {
                    // 1. Real 200 OK JSON round-trip over 127.0.0.1 loopback.
                    OneSayResponse<IReadOnlyList<MyDeviceSummary>> okResp = await client.ListMyDevicesAsync().ConfigureAwait(false);
                    TestAssert.Equal(200, okResp.StatusCode);
                    TestAssert.Equal(0, okResp.Value.Count);
                    TestAssert.Equal("req_00000000000000000000000000", okResp.RequestId);

                    // 2. Real 302 redirect MUST NOT be followed (refused as sdk.redirect_refused).
                    OneSayException redirErr = await TestAssert.ThrowsAsync<OneSayException>(
                        () => client.GetRtcConnectionAsync("conn_redirect")).ConfigureAwait(false);
                    TestAssert.Equal("sdk.redirect_refused", redirErr.ErrorType);
                    TestAssert.Equal(302, redirErr.HttpStatus);
                    TestAssert.Equal(0, server.RedirectTargetHits);

                    // 3. Real oversized Content-Length (> 64 KiB on RTC endpoint) fails closed immediately.
                    OneSayException clTooBig = await TestAssert.ThrowsAsync<OneSayException>(
                        () => client.GetRtcConnectionAsync("conn_cl_oversize")).ConfigureAwait(false);
                    TestAssert.Equal("sdk.response_too_large", clTooBig.ErrorType);

                    // 4. Real chunked streaming response without Content-Length exceeding 64 KiB fails closed mid-stream.
                    OneSayException chunkTooBig = await TestAssert.ThrowsAsync<OneSayException>(
                        () => client.GetRtcConnectionAsync("conn_chunked_oversize")).ConfigureAwait(false);
                    TestAssert.Equal("sdk.response_too_large", chunkTooBig.ErrorType);

                    // 5. Real HTTP 204 No Content round-trip succeeds cleanly.
                    OneSayResponse<JsonElement?> noContent = await client.ExecuteJsonOrNoContentAsync(
                        OneSayOperationId.GetRtcConnection,
                        pathParams: new Dictionary<string, string> { ["connection_id"] = "conn_204" }).ConfigureAwait(false);
                    TestAssert.Equal(204, noContent.StatusCode);
                    TestAssert.Null(noContent.Value);
                }
            }
        }

        private static async Task TestSchemeAndHandlerGuards()
        {
            // Custom HttpClientHandler with AllowAutoRedirect = true MUST be refused at construction.
            using (var badHandler = new HttpClientHandler { AllowAutoRedirect = true })
            {
                TestAssert.Throws<OneSayException>(() => new OneSayHttpClientTransport(badHandler, disposeHandler: false));
            }
            using (var badSockets = new SocketsHttpHandler { AllowAutoRedirect = true })
            {
                TestAssert.Throws<OneSayException>(() => new OneSayHttpClientTransport(badSockets, disposeHandler: false));
            }

            // Non-http/https schemes MUST be rejected by OneSayHttpClientTransport.
            using (var transport = new OneSayHttpClientTransport())
            {
                foreach (string badUrl in new[] { "file:///etc/hosts", "ftp://files.example.invalid/a", "data:text/plain,hello" })
                {
                    await TestAssert.ThrowsAsync<OneSayException>(
                        () => transport.SendAsync(new OneSayHttpRequest(OneSayHttpMethod.Get, badUrl))).ConfigureAwait(false);
                }
            }

            // Defense-in-depth: custom DelegatingHandler rewriting RequestUri to another host is refused.
            using (var sneakyHandler = new MutatingRedirectHandler())
            using (var transport = new OneSayHttpClientTransport(sneakyHandler, disposeHandler: false))
            {
                OneSayException err = await TestAssert.ThrowsAsync<OneSayException>(
                    () => transport.SendAsync(new OneSayHttpRequest(OneSayHttpMethod.Get, "http://127.0.0.1:9/v1/test"))).ConfigureAwait(false);
                TestAssert.Equal("sdk.redirect_refused", err.ErrorType);
            }

            // NIT-2: DelegatingHandler chain deeper than 16 levels fails closed instead of silently skipping inner checks.
            HttpMessageHandler deep = new HttpClientHandler { AllowAutoRedirect = true };
            for (int i = 0; i < 17; i++)
            {
                deep = new PassThroughDelegatingHandler(deep);
            }
            try
            {
                TestAssert.Throws<OneSayException>(() => new OneSayHttpClientTransport(deep, disposeHandler: false));
            }
            finally
            {
                deep.Dispose();
            }
        }

        private static async Task TestSlowBodyTimeoutAndCancel()
        {
            using (var server = new RawLoopbackHttpServer())
            using (var transport = new OneSayHttpClientTransport())
            {
                // 1. Timeout during body streaming completes promptly without deadlock and throws retryable OneSayException.
                var reqTimeout = new OneSayHttpRequest(
                    OneSayHttpMethod.Get,
                    server.BaseUrl + "/v1/rtc/connections/conn_slow_body",
                    timeoutSeconds: 0.25,
                    maxResponseBytes: 65536);

                DateTime started = DateTime.UtcNow;
                OneSayException timeoutErr = await TestAssert.ThrowsAsync<OneSayException>(
                    () => transport.SendAsync(reqTimeout)).ConfigureAwait(false);
                TestAssert.Equal(OneSayErrorCode.ClientNetworkUnavailable, timeoutErr.Code);
                TestAssert.True(timeoutErr.Retryable);
                TestAssert.True((DateTime.UtcNow - started).TotalSeconds < 5.0, "Slow body timeout took too long (possible deadlock)");

                // 2. Caller CancellationToken cancellation during body streaming wakes promptly and throws OperationCanceledException.
                var reqCancel = new OneSayHttpRequest(
                    OneSayHttpMethod.Get,
                    server.BaseUrl + "/v1/rtc/connections/conn_slow_body",
                    timeoutSeconds: 10.0,
                    maxResponseBytes: 65536);

                using (var callerCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
                {
                    DateTime cancelStart = DateTime.UtcNow;
                    await TestAssert.ThrowsAsync<OperationCanceledException>(
                        () => transport.SendAsync(reqCancel, callerCts.Token)).ConfigureAwait(false);
                    TestAssert.True((DateTime.UtcNow - cancelStart).TotalSeconds < 5.0, "Slow body cancellation took too long");
                }
            }
        }

        private sealed class PassThroughDelegatingHandler : DelegatingHandler
        {
            public PassThroughDelegatingHandler(HttpMessageHandler inner) : base(inner)
            {
            }
        }

        private sealed class MutatingRedirectHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                request.RequestUri = new Uri("https://evil.example.invalid/stolen");
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                };
                return Task.FromResult(resp);
            }
        }

        private sealed class RawLoopbackHttpServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private readonly Task _acceptTask;
            private int _redirectTargetHits;

            public RawLoopbackHttpServer()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                BaseUrl = "http://127.0.0.1:" + port;
                _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
            }

            public string BaseUrl { get; }
            public int RedirectTargetHits => Volatile.Read(ref _redirectTargetHits);

            private async Task AcceptLoopAsync(CancellationToken ct)
            {
                while (!ct.IsCancellationRequested)
                {
                    TcpClient? client = null;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        _ = Task.Run(() => HandleClientAsync(client, ct));
                    }
                    catch
                    {
                        client?.Dispose();
                        if (ct.IsCancellationRequested)
                        {
                            break;
                        }
                    }
                }
            }

            private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    try
                    {
                        string requestLine = await ReadRequestLineAsync(stream, ct).ConfigureAwait(false);
                        string[] parts = requestLine.Split(' ');
                        string target = parts.Length >= 2 ? parts[1] : "/";

                        if (target.StartsWith("/redirect-target", StringComparison.Ordinal))
                        {
                            Interlocked.Increment(ref _redirectTargetHits);
                            await WriteResponseAsync(stream, "200 OK", "application/json", "{\"data\":[]}", null, ct).ConfigureAwait(false);
                            return;
                        }

                        if (target.StartsWith("/v1/me/devices", StringComparison.Ordinal))
                        {
                            await WriteResponseAsync(
                                stream,
                                "200 OK",
                                "application/json",
                                "{\"data\":[]}",
                                "X-OneSay-Request-ID: req_00000000000000000000000000\r\n",
                                ct).ConfigureAwait(false);
                            return;
                        }

                        if (target.Contains("conn_redirect", StringComparison.Ordinal))
                        {
                            string raw =
                                "HTTP/1.1 302 Found\r\n" +
                                "Location: " + BaseUrl + "/redirect-target\r\n" +
                                "Content-Length: 0\r\n" +
                                "Connection: close\r\n\r\n";
                            byte[] bytes = Encoding.ASCII.GetBytes(raw);
                            await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
                            return;
                        }

                        if (target.Contains("conn_cl_oversize", StringComparison.Ordinal))
                        {
                            string header =
                                "HTTP/1.1 200 OK\r\n" +
                                "Content-Type: application/json\r\n" +
                                "Content-Length: 70000\r\n" +
                                "Connection: close\r\n\r\n";
                            byte[] hBytes = Encoding.ASCII.GetBytes(header);
                            await stream.WriteAsync(hBytes, 0, hBytes.Length, ct).ConfigureAwait(false);
                            return;
                        }

                        if (target.Contains("conn_chunked_oversize", StringComparison.Ordinal))
                        {
                            string header =
                                "HTTP/1.1 200 OK\r\n" +
                                "Content-Type: application/json\r\n" +
                                "Transfer-Encoding: chunked\r\n" +
                                "Connection: close\r\n\r\n";
                            byte[] hBytes = Encoding.ASCII.GetBytes(header);
                            await stream.WriteAsync(hBytes, 0, hBytes.Length, ct).ConfigureAwait(false);
                            byte[] chunkData = new byte[16384];
                            for (int i = 0; i < chunkData.Length; i++) chunkData[i] = (byte)'a';
                            byte[] chunkHeader = Encoding.ASCII.GetBytes("4000\r\n");
                            byte[] crlf = Encoding.ASCII.GetBytes("\r\n");
                            for (int c = 0; c < 6; c++)
                            {
                                await stream.WriteAsync(chunkHeader, 0, chunkHeader.Length, ct).ConfigureAwait(false);
                                await stream.WriteAsync(chunkData, 0, chunkData.Length, ct).ConfigureAwait(false);
                                await stream.WriteAsync(crlf, 0, crlf.Length, ct).ConfigureAwait(false);
                            }
                            byte[] endChunk = Encoding.ASCII.GetBytes("0\r\n\r\n");
                            await stream.WriteAsync(endChunk, 0, endChunk.Length, ct).ConfigureAwait(false);
                            return;
                        }

                        if (target.Contains("conn_204", StringComparison.Ordinal))
                        {
                            string raw =
                                "HTTP/1.1 204 No Content\r\n" +
                                "X-OneSay-Request-ID: req_00000000000000000000000000\r\n" +
                                "Connection: close\r\n\r\n";
                            byte[] bytes = Encoding.ASCII.GetBytes(raw);
                            await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
                            return;
                        }

                        if (target.Contains("conn_slow_body", StringComparison.Ordinal))
                        {
                            string header =
                                "HTTP/1.1 200 OK\r\n" +
                                "Content-Type: application/json\r\n" +
                                "Content-Length: 100\r\n" +
                                "Connection: close\r\n\r\n" +
                                "{\"partial\":";
                            byte[] bytes = Encoding.ASCII.GetBytes(header);
                            await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
                            await stream.FlushAsync(ct).ConfigureAwait(false);
                            await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                            return;
                        }

                        await WriteResponseAsync(stream, "404 Not Found", "application/json", "{}", null, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }
            }

            private static async Task<string> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
            {
                var ms = new MemoryStream();
                var buf = new byte[1024];
                while (ms.Length < 16384)
                {
                    int read = await stream.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    ms.Write(buf, 0, read);
                    string text = Encoding.ASCII.GetString(ms.ToArray());
                    int headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (headerEnd >= 0)
                    {
                        int lineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
                        return lineEnd >= 0 ? text.Substring(0, lineEnd) : text;
                    }
                }
                return string.Empty;
            }

            private static async Task WriteResponseAsync(
                NetworkStream stream,
                string status,
                string contentType,
                string body,
                string? extraHeaders,
                CancellationToken ct)
            {
                byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                string header =
                    "HTTP/1.1 " + status + "\r\n" +
                    "Content-Type: " + contentType + "\r\n" +
                    (extraHeaders ?? string.Empty) +
                    "Content-Length: " + bodyBytes.Length + "\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] hBytes = Encoding.ASCII.GetBytes(header);
                await stream.WriteAsync(hBytes, 0, hBytes.Length, ct).ConfigureAwait(false);
                if (bodyBytes.Length > 0)
                {
                    await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length, ct).ConfigureAwait(false);
                }
            }

            public void Dispose()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch { }
                try { _acceptTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
                _cts.Dispose();
            }
        }
    }
}
