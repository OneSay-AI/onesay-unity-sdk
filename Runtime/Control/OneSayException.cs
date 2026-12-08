#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Control
{
    /// <summary>Structured error returned by the OneSay Control API or client-side validation layers.</summary>
    public sealed class OneSayException : Exception
    {
        public const double MaxRetryAfterSeconds = 86400.0;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private static readonly string[] HttpDateFormats = new[]
        {
            "r",
            "ddd, dd MMM yyyy HH':'mm':'ss 'GMT'",
            "dddd, dd-MMM-yy HH':'mm':'ss 'GMT'",
            "ddd MMM d HH':'mm':'ss yyyy",
            "ddd MMM  d HH':'mm':'ss yyyy",
        };

        public OneSayException(
            OneSayErrorCode? code,
            string errorMessage,
            string? rawCode = null,
            string errorType = "sdk",
            string? requestId = null,
            int? httpStatus = null,
            long? retryAfterMs = null,
            bool? retryable = null,
            IReadOnlyDictionary<string, JsonElement>? details = null,
            Exception? innerException = null)
            : base(FormatDescription(ResolveRawCode(code, rawCode), errorMessage, httpStatus, requestId, retryAfterMs), innerException)
        {
            Code = code;
            RawCode = ResolveRawCode(code, rawCode);
            ErrorMessage = errorMessage ?? string.Empty;
            ErrorType = string.IsNullOrEmpty(errorType) ? "sdk" : errorType;
            RequestId = string.IsNullOrEmpty(requestId) ? null : requestId;
            HttpStatus = httpStatus;
            RetryAfterMs = retryAfterMs;
            Retryable = retryable ?? (code.HasValue && OneSayErrorCodes.All.TryGetValue(code.Value, out OneSayErrorCodeMetadata? meta) && meta.Retryable);
            Details = CloneDetails(details);
        }

        public OneSayErrorCode? Code { get; }
        public string RawCode { get; }
        public string ErrorMessage { get; }
        public string ErrorType { get; }
        public string? RequestId { get; }
        public int? HttpStatus { get; }
        public long? RetryAfterMs { get; }
        public bool Retryable { get; }
        public IReadOnlyDictionary<string, JsonElement>? Details { get; }

        /// <summary>Parses an RFC 9110 Retry-After header (delta-seconds or IMF-fixdate) into milliseconds.</summary>
        public static long? ParseRetryAfterMs(string? headerValue, DateTimeOffset? referenceTime = null)
        {
            if (string.IsNullOrWhiteSpace(headerValue))
            {
                return null;
            }
            string raw = headerValue.Trim();
            if (double.TryParse(raw, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out double seconds))
            {
                if (!double.IsNaN(seconds) && !double.IsInfinity(seconds) && seconds >= 0.0)
                {
                    double clamped = Math.Min(seconds, MaxRetryAfterSeconds);
                    return (long)Math.Round(clamped * 1000.0, MidpointRounding.AwayFromZero);
                }
                return null;
            }

            if (DateTimeOffset.TryParseExact(
                raw,
                HttpDateFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsedDate))
            {
                DateTimeOffset now = referenceTime ?? DateTimeOffset.UtcNow;
                double deltaSeconds = Math.Max(0.0, (parsedDate - now).TotalSeconds);
                double clamped = Math.Min(deltaSeconds, MaxRetryAfterSeconds);
                return (long)Math.Round(clamped * 1000.0, MidpointRounding.AwayFromZero);
            }

            return null;
        }

        public static OneSayException FromEnvelope(
            OneSayErrorEnvelope envelope,
            int? status = null,
            string? headerRequestId = null,
            long? retryAfterMs = null)
        {
            if (envelope is null)
            {
                throw new ArgumentNullException(nameof(envelope));
            }
            OneSayErrorDetail detail = envelope.Error;
            string? resolvedRequestId = !string.IsNullOrEmpty(detail.RequestId) ? detail.RequestId : headerRequestId;
            long? detailRetryAfterMs = null;
            if (detail.Details is not null && detail.Details.TryGetValue("retry_after_ms", out JsonElement delayElement))
            {
                if (delayElement.ValueKind == JsonValueKind.Number)
                {
                    if (delayElement.TryGetInt64(out long longDelay) && longDelay >= 0)
                    {
                        detailRetryAfterMs = longDelay;
                    }
                    else if (delayElement.TryGetDouble(out double doubleDelay)
                        && !double.IsNaN(doubleDelay)
                        && !double.IsInfinity(doubleDelay)
                        && doubleDelay >= 0.0
                        && doubleDelay <= long.MaxValue)
                    {
                        detailRetryAfterMs = (long)doubleDelay;
                    }
                }
            }

            return new OneSayException(
                code: OneSayErrorCodes.FromWireCode(detail.Code),
                errorMessage: detail.Message,
                rawCode: detail.Code,
                errorType: detail.Type,
                requestId: resolvedRequestId,
                httpStatus: status,
                retryAfterMs: retryAfterMs ?? detailRetryAfterMs,
                retryable: detail.Retryable,
                details: detail.Details);
        }

        public static OneSayException Decode(
            byte[]? data,
            int status,
            string? headerRequestId = null,
            long? retryAfterMs = null)
        {
            if (data is not null && data.Length > 0)
            {
                try
                {
                    string jsonText = StrictUtf8.GetString(data);
                    OneSayErrorEnvelope? envelope = JsonSerializer.Deserialize<OneSayErrorEnvelope>(jsonText);
                    if (envelope is not null && envelope.Error is not null)
                    {
                        return FromEnvelope(envelope, status, headerRequestId, retryAfterMs);
                    }
                }
                catch (DecoderFallbackException)
                {
                }
                catch (JsonException)
                {
                }
                catch (ArgumentNullException)
                {
                }
                catch (NotSupportedException)
                {
                }
            }

            if (status >= 300 && status <= 399)
            {
                return new OneSayException(
                    code: OneSayErrorCode.MessageInvalid,
                    errorMessage: $"OneSay API HTTP {status} redirect was refused.",
                    errorType: "sdk.redirect_refused",
                    requestId: headerRequestId,
                    httpStatus: status,
                    retryAfterMs: retryAfterMs,
                    retryable: false);
            }

            if (status == 429)
            {
                return new OneSayException(
                    code: OneSayErrorCode.RateLimited,
                    errorMessage: "OneSay API returned HTTP 429 rate limited.",
                    errorType: "sdk.http_rate_limited",
                    requestId: headerRequestId,
                    httpStatus: status,
                    retryAfterMs: retryAfterMs,
                    retryable: true);
            }

            if (status >= 500)
            {
                return new OneSayException(
                    code: OneSayErrorCode.ServiceUnavailable,
                    errorMessage: $"OneSay API returned transient HTTP {status}.",
                    errorType: "sdk.http_transient",
                    requestId: headerRequestId,
                    httpStatus: status,
                    retryAfterMs: retryAfterMs,
                    retryable: true);
            }

            return new OneSayException(
                code: OneSayErrorCode.MessageInvalid,
                errorMessage: "OneSay API error response is not a canonical error envelope.",
                errorType: "sdk.response_invalid",
                requestId: headerRequestId,
                httpStatus: status,
                retryAfterMs: retryAfterMs,
                retryable: false);
        }

        public static OneSayException InvalidInput(
            string message,
            OneSayErrorCode code = OneSayErrorCode.MessageInvalid,
            Exception? innerException = null)
        {
            return new OneSayException(
                code: code,
                errorMessage: message,
                errorType: "sdk.invalid_input",
                retryable: false,
                innerException: innerException);
        }

        public static OneSayException ResponseInvalid(
            string message,
            int? status = null,
            string? requestId = null,
            string errorType = "sdk.response_invalid",
            Exception? innerException = null)
        {
            return new OneSayException(
                code: OneSayErrorCode.MessageInvalid,
                errorMessage: message,
                errorType: errorType,
                requestId: requestId,
                httpStatus: status,
                retryable: false,
                innerException: innerException);
        }

        public static OneSayException ForbiddenServerCredential(
            string message = "Server API keys (osp_*) are forbidden in OneSayControlClient. Supply a short-lived user or device bearer token.")
        {
            return new OneSayException(
                code: OneSayErrorCode.TokenInvalid,
                errorMessage: message,
                errorType: "sdk.forbidden_server_credential",
                retryable: false);
        }

        public static OneSayException NetworkUnavailable(
            string message,
            int? status = null,
            string? requestId = null,
            bool retryable = true,
            Exception? innerException = null)
        {
            return new OneSayException(
                code: OneSayErrorCode.ClientNetworkUnavailable,
                errorMessage: message,
                errorType: "sdk.network",
                requestId: requestId,
                httpStatus: status,
                retryable: retryable,
                innerException: innerException);
        }

        public static OneSayException ResponseTooLarge(
            int limitBytes,
            int? status = null,
            string? requestId = null)
        {
            return new OneSayException(
                code: OneSayErrorCode.MessageInvalid,
                errorMessage: $"OneSay API response exceeded the configured {limitBytes}-byte limit.",
                errorType: "sdk.response_too_large",
                requestId: requestId,
                httpStatus: status,
                retryable: false);
        }

        public static OneSayException Cancelled(string? requestId = null, Exception? innerException = null)
        {
            return new OneSayException(
                code: OneSayErrorCode.ClientNetworkUnavailable,
                errorMessage: "OneSay request was cancelled.",
                errorType: "sdk.request_cancelled",
                requestId: requestId,
                retryable: false,
                innerException: innerException);
        }

        private static string ResolveRawCode(OneSayErrorCode? code, string? rawCode)
        {
            if (!string.IsNullOrEmpty(rawCode))
            {
                return rawCode;
            }
            if (code.HasValue && OneSayErrorCodes.All.TryGetValue(code.Value, out OneSayErrorCodeMetadata? meta))
            {
                return meta.WireCode;
            }
            return "message_invalid";
        }

        private static string FormatDescription(
            string rawCode,
            string errorMessage,
            int? status,
            string? requestId,
            long? retryAfterMs)
        {
            var sb = new StringBuilder();
            sb.Append("OneSayException(");
            sb.Append(rawCode);
            sb.Append("): ");
            sb.Append(errorMessage ?? string.Empty);
            if (status.HasValue)
            {
                sb.Append(" status=");
                sb.Append(status.Value.ToString(CultureInfo.InvariantCulture));
            }
            if (!string.IsNullOrEmpty(requestId))
            {
                sb.Append(" request_id=");
                sb.Append(requestId);
            }
            if (retryAfterMs.HasValue)
            {
                sb.Append(" retry_after_ms=");
                sb.Append(retryAfterMs.Value.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static IReadOnlyDictionary<string, JsonElement>? CloneDetails(
            IReadOnlyDictionary<string, JsonElement>? details)
        {
            if (details is null)
            {
                return null;
            }
            var copy = new Dictionary<string, JsonElement>(details.Count, StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonElement> kvp in details)
            {
                copy[kvp.Key] = kvp.Value.Clone();
            }
            return new ReadOnlyDictionary<string, JsonElement>(copy);
        }
    }
}
