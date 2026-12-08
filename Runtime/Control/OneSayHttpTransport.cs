#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Control
{
    /// <summary>Bounded HTTP limits enforced across Control API, RTC admission, and Guest calls.</summary>
    public static class OneSayResponseLimits
    {
        public const int ControlDefaultMaxBytes = 1048576; // 1 MiB
        public const int RtcAndGuestMaxBytes = 65536; // 64 KiB
        public const double DefaultHttpTimeoutSeconds = 15.0;
        public const double MaxHttpTimeoutSeconds = 60.0;
        public const int ReadChunkBytes = 16384;
    }

    /// <summary>Immutable HTTP request passed to an <see cref="IOneSayHttpTransport"/>.</summary>
    public sealed class OneSayHttpRequest
    {
        public OneSayHttpRequest(
            OneSayHttpMethod method,
            string url,
            IReadOnlyDictionary<string, string>? headers = null,
            byte[]? body = null,
            double timeoutSeconds = OneSayResponseLimits.DefaultHttpTimeoutSeconds,
            int maxResponseBytes = OneSayResponseLimits.ControlDefaultMaxBytes)
        {
            Method = method;
            Url = url ?? throw new ArgumentNullException(nameof(url));
            var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (headers is not null)
            {
                foreach (KeyValuePair<string, string> kvp in headers)
                {
                    copy[kvp.Key] = kvp.Value;
                }
            }
            Headers = new ReadOnlyDictionary<string, string>(copy);
            Body = body is null ? null : (byte[])body.Clone();
            TimeoutSeconds = timeoutSeconds;
            MaxResponseBytes = maxResponseBytes;
        }

        public OneSayHttpMethod Method { get; }
        public string Url { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public byte[]? Body { get; }
        public double TimeoutSeconds { get; }
        public int MaxResponseBytes { get; }
    }

    /// <summary>Immutable HTTP response returned by an <see cref="IOneSayHttpTransport"/>.</summary>
    public sealed class OneSayHttpResponse
    {
        public OneSayHttpResponse(
            int statusCode,
            IReadOnlyDictionary<string, string>? headers = null,
            byte[]? body = null)
        {
            StatusCode = statusCode;
            var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (headers is not null)
            {
                foreach (KeyValuePair<string, string> kvp in headers)
                {
                    copy[kvp.Key] = kvp.Value;
                }
            }
            Headers = new ReadOnlyDictionary<string, string>(copy);
            Body = body is null ? Array.Empty<byte>() : (byte[])body.Clone();
        }

        public int StatusCode { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public byte[] Body { get; }

        public string? GetHeaderValue(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            return Headers.TryGetValue(name, out string? value) ? value : null;
        }

        public string? RequestId => GetHeaderValue(OneSaySpecMetadata.RequestIdHeader);

        public long? RetryAfterMs => OneSayException.ParseRetryAfterMs(GetHeaderValue("Retry-After"));
    }

    /// <summary>Injectable HTTP transport abstraction for OneSay Control API requests.</summary>
    public interface IOneSayHttpTransport
    {
        Task<OneSayHttpResponse> SendAsync(OneSayHttpRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Bounded zero-dependency HttpClient transport for .NET and Unity C#.
    /// Refuses HTTP 3xx redirects, enforces http/https scheme validation, bounds streaming reads to
    /// 1 MiB (Control) or 64 KiB (RTC and Guest), and applies unified CancellationTokenSource deadlines.
    /// </summary>
    public sealed class OneSayHttpClientTransport : IOneSayHttpTransport, IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private bool _disposed;

        public OneSayHttpClientTransport()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
            };
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _ownsHttpClient = true;
        }

        public OneSayHttpClientTransport(HttpMessageHandler handler, bool disposeHandler = false)
        {
            if (handler is null)
            {
                throw new ArgumentNullException(nameof(handler));
            }
            AssertNoAutoRedirectHandler(handler);
            _httpClient = new HttpClient(handler, disposeHandler)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _ownsHttpClient = true;
        }

        public async Task<OneSayHttpResponse> SendAsync(
            OneSayHttpRequest request,
            CancellationToken cancellationToken = default)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(OneSayHttpClientTransport));
            }
            if (request is null)
            {
                throw new ArgumentNullException(nameof(request));
            }
            if (string.IsNullOrWhiteSpace(request.Url))
            {
                throw OneSayException.InvalidInput("OneSay HTTP request URL must be a non-empty string.");
            }
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out Uri? uri) || uri is null || !uri.IsAbsoluteUri)
            {
                throw OneSayException.InvalidInput("OneSay HTTP request URL is malformed.");
            }
            string scheme = uri.Scheme.ToLowerInvariant();
            if ((!string.Equals(scheme, "http", StringComparison.Ordinal)
                && !string.Equals(scheme, "https", StringComparison.Ordinal))
                || string.IsNullOrEmpty(uri.Host))
            {
                throw OneSayException.InvalidInput("OneSayHttpClientTransport only supports http:// and https:// URLs.");
            }
            if (request.MaxResponseBytes < 1)
            {
                throw OneSayException.InvalidInput("MaxResponseBytes must be >= 1.");
            }
            if (double.IsNaN(request.TimeoutSeconds)
                || double.IsInfinity(request.TimeoutSeconds)
                || request.TimeoutSeconds <= 0.0)
            {
                throw OneSayException.InvalidInput("TimeoutSeconds must be > 0.");
            }

            double clampedTimeout = Math.Min(Math.Max(request.TimeoutSeconds, 0.05), OneSayResponseLimits.MaxHttpTimeoutSeconds);

            using (var httpRequest = new HttpRequestMessage(ToHttpMethod(request.Method), uri))
            {
                string? contentType = null;
                foreach (KeyValuePair<string, string> kvp in request.Headers)
                {
                    if (string.Equals(kvp.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        contentType = kvp.Value;
                        continue;
                    }
                    if (!httpRequest.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value))
                    {
                        throw OneSayException.InvalidInput($"Invalid HTTP request header '{kvp.Key}'.");
                    }
                }

                if (request.Body is not null)
                {
                    var content = new ByteArrayContent(request.Body);
                    if (!string.IsNullOrEmpty(contentType))
                    {
                        try
                        {
                            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                        }
                        catch (FormatException ex)
                        {
                            throw OneSayException.InvalidInput($"Invalid Content-Type header '{contentType}'.", innerException: ex);
                        }
                    }
                    else
                    {
                        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    }
                    httpRequest.Content = content;
                }

                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    linkedCts.CancelAfter(TimeSpan.FromSeconds(clampedTimeout));
                    HttpResponseMessage? response = null;
                    try
                    {
                        response = await _httpClient.SendAsync(
                            httpRequest,
                            HttpCompletionOption.ResponseHeadersRead,
                            linkedCts.Token).ConfigureAwait(false);

                        // Defense-in-depth: refuse any custom delegating handler that followed a redirect.
                        Uri? finalUri = response.RequestMessage?.RequestUri;
                        if (finalUri is not null
                            && !string.Equals(finalUri.AbsoluteUri, uri.AbsoluteUri, StringComparison.Ordinal))
                        {
                            throw new OneSayException(
                                code: OneSayErrorCode.MessageInvalid,
                                errorMessage: "HTTP redirect is forbidden for OneSay Control API requests.",
                                errorType: "sdk.redirect_refused",
                                httpStatus: (int)response.StatusCode,
                                retryable: false);
                        }

                        int statusCode = (int)response.StatusCode;
                        Dictionary<string, string> headers = CollectHeaders(response);
                        string? requestId = headers.TryGetValue(OneSaySpecMetadata.RequestIdHeader, out string? reqIdVal)
                            ? reqIdVal
                            : null;

                        // Refuse 3xx redirects immediately without following.
                        if (statusCode >= 300 && statusCode <= 399)
                        {
                            return new OneSayHttpResponse(statusCode, headers, Array.Empty<byte>());
                        }

                        // Pre-check Content-Length before streaming body bytes.
                        if (headers.TryGetValue("Content-Length", out string? rawContentLength))
                        {
                            if (!long.TryParse(rawContentLength.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long declaredLength)
                                || declaredLength < 0
                                || declaredLength > request.MaxResponseBytes)
                            {
                                throw OneSayException.ResponseTooLarge(request.MaxResponseBytes, statusCode, requestId);
                            }
                        }

                        byte[] body = await ReadBoundedBodyAsync(
                            response,
                            request.MaxResponseBytes,
                            statusCode,
                            requestId,
                            linkedCts.Token).ConfigureAwait(false);

                        return new OneSayHttpResponse(statusCode, headers, body);
                    }
                    catch (OneSayException)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                    catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                    catch (OperationCanceledException ex)
                    {
                        throw OneSayException.NetworkUnavailable(
                            "OneSay HTTP request timed out.",
                            retryable: true,
                            innerException: ex);
                    }
                    catch (ObjectDisposedException ex) when (linkedCts.IsCancellationRequested)
                    {
                        throw OneSayException.NetworkUnavailable(
                            "OneSay HTTP request timed out.",
                            retryable: true,
                            innerException: ex);
                    }
                    catch (Exception) when (cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                    catch (Exception ex) when (ex is HttpRequestException || ex is IOException)
                    {
                        throw OneSayException.NetworkUnavailable(
                            $"OneSay HTTP request failed: {ex.Message}",
                            retryable: true,
                            innerException: ex);
                    }
                    finally
                    {
                        if (response is not null)
                        {
                            response.Dispose();
                        }
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }

        private static void AssertNoAutoRedirectHandler(HttpMessageHandler handler)
        {
            HttpMessageHandler? current = handler;
            int depth = 0;
            while (current is not null && depth < 16)
            {
                if (current is HttpClientHandler clientHandler && clientHandler.AllowAutoRedirect)
                {
                    throw OneSayException.InvalidInput(
                        "HttpClientHandler.AllowAutoRedirect must be false to prevent credential forwarding across redirects.");
                }
#if NET5_0_OR_GREATER || NETCOREAPP2_1_OR_GREATER
                if (current is SocketsHttpHandler socketsHandler && socketsHandler.AllowAutoRedirect)
                {
                    throw OneSayException.InvalidInput(
                        "SocketsHttpHandler.AllowAutoRedirect must be false to prevent credential forwarding across redirects.");
                }
#endif
                if (current is DelegatingHandler delegating)
                {
                    current = delegating.InnerHandler;
                    depth++;
                    continue;
                }
                break;
            }
            if (current is not null && depth >= 16)
            {
                throw OneSayException.InvalidInput(
                    "HttpMessageHandler delegating chain exceeds maximum supported depth (16).");
            }
        }

        private static HttpMethod ToHttpMethod(OneSayHttpMethod method)
        {
            switch (method)
            {
                case OneSayHttpMethod.Get: return HttpMethod.Get;
                case OneSayHttpMethod.Post: return HttpMethod.Post;
                case OneSayHttpMethod.Put: return HttpMethod.Put;
                case OneSayHttpMethod.Patch: return new HttpMethod("PATCH");
                case OneSayHttpMethod.Delete: return HttpMethod.Delete;
                case OneSayHttpMethod.Head: return HttpMethod.Head;
                case OneSayHttpMethod.Options: return HttpMethod.Options;
                case OneSayHttpMethod.Trace: return HttpMethod.Trace;
                default: throw OneSayException.InvalidInput($"Unsupported HTTP method '{method}'.");
            }
        }

        private static Dictionary<string, string> CollectHeaders(HttpResponseMessage response)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IEnumerable<string>> h in response.Headers)
            {
                map[h.Key] = string.Join(", ", h.Value);
            }
            if (response.Content is not null)
            {
                foreach (KeyValuePair<string, IEnumerable<string>> h in response.Content.Headers)
                {
                    map[h.Key] = string.Join(", ", h.Value);
                }
            }
            return map;
        }

        private static async Task<byte[]> ReadBoundedBodyAsync(
            HttpResponseMessage response,
            int maxBytes,
            int statusCode,
            string? requestId,
            CancellationToken cancellationToken)
        {
            if (response.Content is null)
            {
                return Array.Empty<byte>();
            }

            // Dispose response on cancellation so blocking network stream reads wake immediately without deadlock.
            using (cancellationToken.Register(() =>
            {
                try
                {
                    response.Dispose();
                }
                catch
                {
                }
            }))
            {
#if NET5_0_OR_GREATER
                using (Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
#else
                using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
#endif
                using (var bufferStream = new MemoryStream())
                {
                    var chunk = new byte[Math.Min(OneSayResponseLimits.ReadChunkBytes, maxBytes + 1)];
                    int total = 0;
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int remaining = maxBytes - total;
                        int toRead = Math.Min(chunk.Length, remaining + 1);
                        int read = await stream.ReadAsync(chunk, 0, toRead, cancellationToken).ConfigureAwait(false);
                        if (read <= 0)
                        {
                            break;
                        }
                        if (total + read > maxBytes)
                        {
                            throw OneSayException.ResponseTooLarge(maxBytes, statusCode, requestId);
                        }
                        bufferStream.Write(chunk, 0, read);
                        total += read;
                    }
                    return bufferStream.ToArray();
                }
            }
        }
    }
}
