#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Control
{
    /// <summary>Validated result of an RFC 8628 hardware companion QR pairing URL.</summary>
    public sealed class ParsedPairingQrCode
    {
        public ParsedPairingQrCode(
            string url,
            string host,
            string path,
            string userCode,
            string formattedUserCode)
        {
            Url = url ?? throw new ArgumentNullException(nameof(url));
            Host = host ?? throw new ArgumentNullException(nameof(host));
            Path = path ?? throw new ArgumentNullException(nameof(path));
            UserCode = userCode ?? throw new ArgumentNullException(nameof(userCode));
            FormattedUserCode = formattedUserCode ?? throw new ArgumentNullException(nameof(formattedUserCode));
        }

        public string Url { get; }
        public string Host { get; }
        public string Path { get; }
        public string UserCode { get; }
        public string FormattedUserCode { get; }
    }

    /// <summary>RFC 8628 hardware companion pairing helpers (Crockford Base32 normalization, QR URL parsing, zero-secret guard).</summary>
    public static class OneSayHardwarePairing
    {
        public const int PairingCodeLength = 6;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly string LegacyForbiddenDomain = string.Join(".", new[] { "onesay", "io" });

        private static readonly HashSet<string> ExactAllowedPaths = new HashSet<string>(StringComparer.Ordinal)
        {
            "/pair",
            "/pair/",
            "/cloud/pair",
            "/cloud/pair/",
        };

        private static readonly HashSet<string> ForbiddenSecretFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "device_secret",
            "device_code",
            "provisioning_code",
            "secret_hash",
        };

        private static readonly HashSet<char> Separators = new HashSet<char>
        {
            ' ',
            '\t',
            '\r',
            '\n',
            '-',
            '_',
            '\u00B7',
            '\u2022',
            '\u2027',
            '\u2219',
            '\u2013',
            '\u2014',
            '\uFF0D',
        };

        private const string CrockfordBase32Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        /// <summary>Normalizes a 6-character Crockford Base32 hardware pairing code (O-&gt;0, I/L-&gt;1, rejects U and non-ASCII).</summary>
        public static string NormalizePairingUserCode(string? raw)
        {
            if (raw is null)
            {
                throw OneSayException.InvalidInput(
                    "Hardware pairing code must be a string.",
                    OneSayErrorCode.PairingCodeInvalid);
            }
            var chars = new char[PairingCodeLength];
            int count = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (Separators.Contains(ch))
                {
                    continue;
                }
                if (ch >= 0x80)
                {
                    throw OneSayException.InvalidInput(
                        "Hardware pairing code must contain only Crockford Base32 ASCII characters.",
                        OneSayErrorCode.PairingCodeInvalid);
                }
                char upper = char.ToUpperInvariant(ch);
                if (upper == 'O')
                {
                    upper = '0';
                }
                else if (upper == 'I' || upper == 'L')
                {
                    upper = '1';
                }
                if (CrockfordBase32Alphabet.IndexOf(upper) < 0)
                {
                    throw OneSayException.InvalidInput(
                        "Hardware pairing code contains an invalid character (note: 'U' is not valid in Crockford Base32).",
                        OneSayErrorCode.PairingCodeInvalid);
                }
                if (count >= PairingCodeLength)
                {
                    throw OneSayException.InvalidInput(
                        $"Hardware pairing code must be exactly {PairingCodeLength} characters.",
                        OneSayErrorCode.PairingCodeInvalid);
                }
                chars[count++] = upper;
            }
            if (count != PairingCodeLength)
            {
                throw OneSayException.InvalidInput(
                    $"Hardware pairing code must be exactly {PairingCodeLength} characters.",
                    OneSayErrorCode.PairingCodeInvalid);
            }
            return new string(chars);
        }

        /// <summary>Formats a valid 6-character pairing code as XXX-XXX.</summary>
        public static string FormatPairingUserCode(string? raw)
        {
            string normalized = NormalizePairingUserCode(raw);
            return normalized.Substring(0, 3) + "-" + normalized.Substring(3, 3);
        }

        /// <summary>
        /// Parses and validates an RFC 8628 hardware companion QR pairing URL.
        /// Rejects fragments (#...), embedded credentials, duplicate code/user_code parameters,
        /// non-whitelisted paths (exact whitelist: /pair, /pair/, /cloud/pair, /cloud/pair/),
        /// retired legacy domains, control characters, and invalid Crockford Base32 codes.
        /// </summary>
        public static ParsedPairingQrCode ParsePairingQrUrl(
            string? rawUrl,
            IEnumerable<string>? allowedHosts = null)
        {
            if (rawUrl is null)
            {
                throw OneSayException.InvalidInput("Pairing QR URL must be a string.", OneSayErrorCode.PairingCodeInvalid);
            }
            for (int i = 0; i < rawUrl.Length; i++)
            {
                char ch = rawUrl[i];
                if (ch < 0x20 || ch == 0x7F || ch == '\\')
                {
                    throw OneSayException.InvalidInput(
                        "Pairing QR URL contains invalid control characters.",
                        OneSayErrorCode.PairingCodeInvalid);
                }
            }

            string trimmed = rawUrl.Trim(' ');
            if (trimmed.Length == 0 || trimmed.Length > 2048)
            {
                throw OneSayException.InvalidInput(
                    "Pairing QR URL is empty or too long.",
                    OneSayErrorCode.PairingCodeInvalid);
            }
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (char.IsWhiteSpace(trimmed[i]))
                {
                    throw OneSayException.InvalidInput(
                        "Pairing QR URL must not contain embedded whitespace.",
                        OneSayErrorCode.PairingCodeInvalid);
                }
            }
            if (trimmed.IndexOf('#') >= 0)
            {
                throw OneSayException.InvalidInput(
                    "Pairing QR URL must not contain a fragment (#).",
                    OneSayErrorCode.PairingCodeInvalid);
            }

            int schemeSep = trimmed.IndexOf("://", StringComparison.Ordinal);
            if (schemeSep <= 0)
            {
                throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
            }
            int authorityStart = schemeSep + 3;
            int pathStart = trimmed.IndexOf('/', authorityStart);
            int queryStart = trimmed.IndexOf('?', authorityStart);
            int authorityEnd;
            if (pathStart >= 0 && (queryStart < 0 || pathStart < queryStart))
            {
                authorityEnd = pathStart;
            }
            else if (queryStart >= 0)
            {
                authorityEnd = queryStart;
            }
            else
            {
                authorityEnd = trimmed.Length;
            }

            string rawAuthority = trimmed.Substring(authorityStart, authorityEnd - authorityStart);
            if (rawAuthority.Length == 0)
            {
                throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
            }
            if (rawAuthority.IndexOf('@') >= 0)
            {
                throw OneSayException.InvalidInput(
                    "Pairing QR URL must not contain embedded credentials.",
                    OneSayErrorCode.PairingCodeInvalid);
            }
            ValidateRawAuthorityPort(rawAuthority);

            string rawPath;
            string rawQuery;
            if (pathStart >= 0 && (queryStart < 0 || pathStart < queryStart))
            {
                rawPath = queryStart >= 0
                    ? trimmed.Substring(pathStart, queryStart - pathStart)
                    : trimmed.Substring(pathStart);
                rawQuery = queryStart >= 0 ? trimmed.Substring(queryStart + 1) : string.Empty;
            }
            else
            {
                rawPath = "/";
                rawQuery = queryStart >= 0 ? trimmed.Substring(queryStart + 1) : string.Empty;
            }

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) || uri is null || !uri.IsAbsoluteUri)
            {
                throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
            }
            if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            {
                throw OneSayException.InvalidInput(
                    "Pairing QR URL must not contain embedded credentials or fragments.",
                    OneSayErrorCode.PairingCodeInvalid);
            }

            string scheme = uri.Scheme.ToLowerInvariant();
            string rawHost = uri.Host.ToLowerInvariant();
            string unbracketedHost = rawHost.StartsWith("[", StringComparison.Ordinal) && rawHost.EndsWith("]", StringComparison.Ordinal)
                ? rawHost.Substring(1, rawHost.Length - 2)
                : rawHost;
            string normalizedHost = unbracketedHost.TrimEnd('.');
            if (normalizedHost.Length == 0)
            {
                throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
            }
            if (string.Equals(normalizedHost, LegacyForbiddenDomain, StringComparison.Ordinal)
                || normalizedHost.EndsWith("." + LegacyForbiddenDomain, StringComparison.Ordinal))
            {
                throw OneSayException.InvalidInput(
                    "Pairing QR URL must not target a retired legacy domain.",
                    OneSayErrorCode.PairingCodeInvalid);
            }

            bool isLoopback = string.Equals(normalizedHost, "localhost", StringComparison.Ordinal)
                || string.Equals(normalizedHost, "127.0.0.1", StringComparison.Ordinal)
                || string.Equals(normalizedHost, "::1", StringComparison.Ordinal);
            if (!(string.Equals(scheme, "https", StringComparison.Ordinal)
                || (string.Equals(scheme, "http", StringComparison.Ordinal) && isLoopback)))
            {
                throw OneSayException.InvalidInput(
                    "Pairing QR URL must use HTTPS (or loopback HTTP for local development).",
                    OneSayErrorCode.PairingCodeInvalid);
            }

            if (allowedHosts is not null)
            {
                var allowed = new HashSet<string>(StringComparer.Ordinal);
                foreach (string h in allowedHosts)
                {
                    if (!string.IsNullOrWhiteSpace(h))
                    {
                        string cleaned = h.Trim().ToLowerInvariant().TrimEnd('.');
                        if (cleaned.Length > 0)
                        {
                            allowed.Add(cleaned);
                        }
                    }
                }
                if (!allowed.Contains(normalizedHost))
                {
                    throw OneSayException.InvalidInput(
                        $"Pairing QR URL host '{normalizedHost}' is not in the configured allowed host list.",
                        OneSayErrorCode.PairingCodeInvalid);
                }
            }

            // Strict exact raw path whitelist: only /pair, /pair/, /cloud/pair, /cloud/pair/.
            if (!ExactAllowedPaths.Contains(rawPath))
            {
                throw OneSayException.InvalidInput(
                    $"Pairing QR URL path '{rawPath}' must be '/pair', '/pair/', '/cloud/pair', or '/cloud/pair/'.",
                    OneSayErrorCode.PairingCodeInvalid);
            }

            List<KeyValuePair<string, string>> queryPairs = ParseRawQuery(rawQuery);
            var codeValues = new List<string>();
            for (int i = 0; i < queryPairs.Count; i++)
            {
                string key = queryPairs[i].Key;
                if (string.Equals(key, "code", StringComparison.Ordinal)
                    || string.Equals(key, "user_code", StringComparison.Ordinal))
                {
                    codeValues.Add(queryPairs[i].Value);
                }
            }

            if (codeValues.Count != 1 || string.IsNullOrEmpty(codeValues[0]))
            {
                throw OneSayException.InvalidInput(
                    "Pairing QR URL must contain exactly one non-empty 'code' or 'user_code' query parameter.",
                    OneSayErrorCode.PairingCodeInvalid);
            }

            string normalizedCode = NormalizePairingUserCode(codeValues[0]);
            string formattedCode = normalizedCode.Substring(0, 3) + "-" + normalizedCode.Substring(3, 3);
            string canonicalPath = rawPath.EndsWith("/", StringComparison.Ordinal)
                ? rawPath.Substring(0, rawPath.Length - 1)
                : rawPath;

            return new ParsedPairingQrCode(
                url: trimmed,
                host: normalizedHost,
                path: canonicalPath,
                userCode: normalizedCode,
                formattedUserCode: formattedCode);
        }

        /// <summary>Recursively verifies that companion pairing JSON responses contain zero forbidden secret fields.</summary>
        public static void AssertNoForbiddenSecretFields(byte[] rawBody)
        {
            if (rawBody is null || rawBody.Length == 0)
            {
                return;
            }
            try
            {
                string text = StrictUtf8.GetString(rawBody);
                using (JsonDocument doc = JsonDocument.Parse(text))
                {
                    AssertNoForbiddenSecretFields(doc.RootElement);
                }
            }
            catch (OneSayException)
            {
                throw;
            }
            catch (Exception ex) when (ex is DecoderFallbackException || ex is JsonException)
            {
                throw OneSayException.ResponseInvalid("Companion pairing response is not valid JSON.", innerException: ex);
            }
        }

        /// <summary>Recursively verifies that a decoded JSON element contains zero forbidden pairing secret fields.</summary>
        public static void AssertNoForbiddenSecretFields(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty prop in element.EnumerateObject())
                    {
                        if (ForbiddenSecretFields.Contains(prop.Name))
                        {
                            throw new OneSayException(
                                code: OneSayErrorCode.MessageInvalid,
                                errorMessage: $"Companion pairing response unexpectedly contained forbidden secret field '{prop.Name}'.",
                                errorType: "sdk.pairing_secret_violation",
                                retryable: false);
                        }
                        AssertNoForbiddenSecretFields(prop.Value);
                    }
                    break;

                case JsonValueKind.Array:
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        AssertNoForbiddenSecretFields(item);
                    }
                    break;
            }
        }

        /// <summary>Convenience wrapper for <see cref="OneSayControlClient.LookupDevicePairingAsync"/>.</summary>
        public static Task<OneSayResponse<DevicePairingLookupResource>> LookupDevicePairingAsync(
            OneSayControlClient client,
            string userCode,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (client is null)
            {
                throw new ArgumentNullException(nameof(client));
            }
            return client.LookupDevicePairingAsync(userCode, timeoutSeconds, cancellationToken);
        }

        /// <summary>Convenience wrapper for <see cref="OneSayControlClient.ClaimDevicePairingAsync"/>.</summary>
        public static Task<OneSayResponse<DevicePairingClaimResource>> ClaimDevicePairingAsync(
            OneSayControlClient client,
            DevicePairingConfirmRequest request,
            string? idempotencyKey = null,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (client is null)
            {
                throw new ArgumentNullException(nameof(client));
            }
            return client.ClaimDevicePairingAsync(request, idempotencyKey, timeoutSeconds, cancellationToken);
        }

        /// <summary>Convenience wrapper for <see cref="OneSayControlClient.ListMyDevicesAsync"/>.</summary>
        public static Task<OneSayResponse<IReadOnlyList<MyDeviceSummary>>> ListMyDevicesAsync(
            OneSayControlClient client,
            bool includeRevoked = false,
            double? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (client is null)
            {
                throw new ArgumentNullException(nameof(client));
            }
            return client.ListMyDevicesAsync(includeRevoked, timeoutSeconds, cancellationToken);
        }

        private static List<KeyValuePair<string, string>> ParseRawQuery(string rawQuery)
        {
            var result = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrEmpty(rawQuery))
            {
                return result;
            }
            string[] parts = rawQuery.Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0)
                {
                    continue;
                }
                int eq = part.IndexOf('=');
                string rawKey = eq >= 0 ? part.Substring(0, eq) : part;
                string rawVal = eq >= 0 ? part.Substring(eq + 1) : string.Empty;
                result.Add(new KeyValuePair<string, string>(DecodeQueryComponent(rawKey), DecodeQueryComponent(rawVal)));
            }
            return result;
        }

        private static string DecodeQueryComponent(string raw)
        {
            string withSpaces = raw.Replace('+', ' ');
            try
            {
                return Uri.UnescapeDataString(withSpaces);
            }
            catch (UriFormatException ex)
            {
                throw OneSayException.InvalidInput(
                    "Pairing QR URL contains malformed percent-encoding.",
                    OneSayErrorCode.PairingCodeInvalid,
                    ex);
            }
        }

        private static void ValidateRawAuthorityPort(string rawAuthority)
        {
            string? portText = null;
            if (rawAuthority[0] == '[')
            {
                int closeBracket = rawAuthority.IndexOf(']');
                if (closeBracket <= 1)
                {
                    throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
                }
                if (closeBracket + 1 < rawAuthority.Length)
                {
                    if (rawAuthority[closeBracket + 1] != ':')
                    {
                        throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
                    }
                    portText = rawAuthority.Substring(closeBracket + 2);
                }
            }
            else
            {
                int colon = rawAuthority.IndexOf(':');
                if (colon >= 0)
                {
                    if (rawAuthority.IndexOf(':', colon + 1) >= 0)
                    {
                        throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
                    }
                    portText = rawAuthority.Substring(colon + 1);
                }
            }
            if (portText is not null)
            {
                if (portText.Length == 0)
                {
                    throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
                }
                for (int i = 0; i < portText.Length; i++)
                {
                    if (portText[i] < '0' || portText[i] > '9')
                    {
                        throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
                    }
                }
                if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
                    || port < 1 || port > 65535)
                {
                    throw OneSayException.InvalidInput("Pairing QR URL is malformed.", OneSayErrorCode.PairingCodeInvalid);
                }
            }
        }
    }
}
