#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Control
{
    /// <summary>Deterministic OneSay canonical JSON serialization (raw UTF-8 key order, HTML/line-separator escaping).</summary>
    public static class OneSayCanonicalJson
    {
        public const long MaxSafeInteger = 9007199254740991L;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>Computes the lowercase 64-character hexadecimal SHA-256 digest of raw bytes.</summary>
        public static string Sha256Hex(byte[] data)
        {
            if (data is null)
            {
                throw new ArgumentNullException(nameof(data));
            }
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                return ToLowerHex(hash);
            }
        }

        /// <summary>Computes the lowercase 64-character hexadecimal SHA-256 digest of a UTF-8 string.</summary>
        public static string Sha256Hex(string utf8Text)
        {
            if (utf8Text is null)
            {
                throw new ArgumentNullException(nameof(utf8Text));
            }
            byte[] raw;
            try
            {
                raw = StrictUtf8.GetBytes(utf8Text);
            }
            catch (EncoderFallbackException ex)
            {
                throw OneSayException.InvalidInput(
                    "UTF-8 string contains unpaired surrogate code points.",
                    OneSayErrorCode.ConsentRequestMismatch,
                    ex);
            }
            return Sha256Hex(raw);
        }

        /// <summary>Strictly parses a JSON string and emits its deterministic canonical JSON representation.</summary>
        public static string CanonicalizeJson(string rawJson, bool allowNegativeOrFloating = false)
        {
            if (rawJson is null)
            {
                throw OneSayException.InvalidInput("Input must be a JSON string.", OneSayErrorCode.ConsentRequestMismatch);
            }
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(
                    rawJson,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                    }))
                {
                    return Canonicalize(doc.RootElement, allowNegativeOrFloating);
                }
            }
            catch (OneSayException)
            {
                throw;
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException || ex is InvalidOperationException || ex is EncoderFallbackException)
            {
                throw OneSayException.InvalidInput(
                    $"Input is not valid strict JSON for canonical serialization: {ex.Message}",
                    OneSayErrorCode.ConsentRequestMismatch,
                    ex);
            }
        }

        /// <summary>Serializes a <see cref="JsonElement"/> into deterministic OneSay canonical JSON.</summary>
        public static string Canonicalize(JsonElement element, bool allowNegativeOrFloating = false)
        {
            var sb = new StringBuilder();
            EncodeElement(element, sb, allowNegativeOrFloating);
            return sb.ToString();
        }

        /// <summary>Serializes an in-memory .NET object graph into deterministic OneSay canonical JSON.</summary>
        public static string Canonicalize(object? value, bool allowNegativeOrFloating = false)
        {
            var sb = new StringBuilder();
            EncodeObject(value, sb, allowNegativeOrFloating);
            return sb.ToString();
        }

        private static void EncodeElement(JsonElement element, StringBuilder sb, bool allowNegativeOrFloating)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    sb.Append("null");
                    return;

                case JsonValueKind.True:
                    sb.Append("true");
                    return;

                case JsonValueKind.False:
                    sb.Append("false");
                    return;

                case JsonValueKind.String:
                    EscapeString(element.GetString() ?? string.Empty, sb);
                    return;

                case JsonValueKind.Number:
                    EncodeRawJsonNumber(element.GetRawText(), sb, allowNegativeOrFloating);
                    return;

                case JsonValueKind.Array:
                    sb.Append('[');
                    bool firstArr = true;
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        if (!firstArr)
                        {
                            sb.Append(',');
                        }
                        firstArr = false;
                        EncodeElement(item, sb, allowNegativeOrFloating);
                    }
                    sb.Append(']');
                    return;

                case JsonValueKind.Object:
                    EncodeJsonObject(element, sb, allowNegativeOrFloating);
                    return;

                default:
                    throw OneSayException.InvalidInput(
                        $"Unsupported JSON value kind '{element.ValueKind}' for canonical serialization.",
                        OneSayErrorCode.ConsentRequestMismatch);
            }
        }

        private static void EncodeJsonObject(JsonElement element, StringBuilder sb, bool allowNegativeOrFloating)
        {
            var entries = new List<KeyValuePair<byte[], JsonProperty>>();
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty prop in element.EnumerateObject())
            {
                if (!seenKeys.Add(prop.Name))
                {
                    throw OneSayException.InvalidInput(
                        $"Duplicate JSON object key '{prop.Name}'.",
                        OneSayErrorCode.ConsentRequestMismatch);
                }
                byte[] keyBytes = EncodeKeyUtf8(prop.Name);
                entries.Add(new KeyValuePair<byte[], JsonProperty>(keyBytes, prop));
            }
            entries.Sort((left, right) => CompareUtf8Bytes(left.Key, right.Key));

            sb.Append('{');
            for (int i = 0; i < entries.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }
                EscapeString(entries[i].Value.Name, sb);
                sb.Append(':');
                EncodeElement(entries[i].Value.Value, sb, allowNegativeOrFloating);
            }
            sb.Append('}');
        }

        private static void EncodeObject(object? value, StringBuilder sb, bool allowNegativeOrFloating)
        {
            if (value is null)
            {
                sb.Append("null");
                return;
            }
            if (value is JsonElement jsonElement)
            {
                EncodeElement(jsonElement, sb, allowNegativeOrFloating);
                return;
            }
            if (value is JsonDocument jsonDoc)
            {
                EncodeElement(jsonDoc.RootElement, sb, allowNegativeOrFloating);
                return;
            }
            if (value is bool b)
            {
                sb.Append(b ? "true" : "false");
                return;
            }
            if (value is string s)
            {
                EscapeString(s, sb);
                return;
            }
            if (value is byte u8)
            {
                EncodeInteger(u8, sb, allowNegativeOrFloating);
                return;
            }
            if (value is sbyte i8)
            {
                EncodeInteger(i8, sb, allowNegativeOrFloating);
                return;
            }
            if (value is short i16)
            {
                EncodeInteger(i16, sb, allowNegativeOrFloating);
                return;
            }
            if (value is ushort u16)
            {
                EncodeInteger(u16, sb, allowNegativeOrFloating);
                return;
            }
            if (value is int i32)
            {
                EncodeInteger(i32, sb, allowNegativeOrFloating);
                return;
            }
            if (value is uint u32)
            {
                EncodeInteger(u32, sb, allowNegativeOrFloating);
                return;
            }
            if (value is long i64)
            {
                EncodeInteger(i64, sb, allowNegativeOrFloating);
                return;
            }
            if (value is ulong u64)
            {
                if (!allowNegativeOrFloating && u64 > (ulong)MaxSafeInteger)
                {
                    throw OneSayException.InvalidInput(
                        "Canonical Consent JSON requires non-negative safe integers.",
                        OneSayErrorCode.ConsentRequestMismatch);
                }
                sb.Append(u64.ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is float f32)
            {
                EncodeDouble(f32, sb, allowNegativeOrFloating);
                return;
            }
            if (value is double f64)
            {
                EncodeDouble(f64, sb, allowNegativeOrFloating);
                return;
            }
            if (value is IReadOnlyDictionary<string, object?> roDict)
            {
                EncodeStringObjectMap(roDict, sb, allowNegativeOrFloating);
                return;
            }
            if (value is IDictionary<string, object?> dict)
            {
                EncodeStringObjectMap(dict, sb, allowNegativeOrFloating);
                return;
            }
            if (value is IReadOnlyDictionary<string, string> roStrDict)
            {
                var entries = new List<KeyValuePair<byte[], KeyValuePair<string, string>>>();
                foreach (KeyValuePair<string, string> kvp in roStrDict)
                {
                    if (kvp.Key is null)
                    {
                        throw OneSayException.InvalidInput(
                            "Canonical JSON object keys must be non-null strings.",
                            OneSayErrorCode.ConsentRequestMismatch);
                    }
                    entries.Add(new KeyValuePair<byte[], KeyValuePair<string, string>>(EncodeKeyUtf8(kvp.Key), kvp));
                }
                entries.Sort((l, r) => CompareUtf8Bytes(l.Key, r.Key));
                sb.Append('{');
                for (int i = 0; i < entries.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    EscapeString(entries[i].Value.Key, sb);
                    sb.Append(':');
                    if (entries[i].Value.Value is null) sb.Append("null");
                    else EscapeString(entries[i].Value.Value, sb);
                }
                sb.Append('}');
                return;
            }
            if (value is IDictionary rawDict)
            {
                var entries = new List<KeyValuePair<byte[], KeyValuePair<string, object?>>>();
                foreach (DictionaryEntry entry in rawDict)
                {
                    if (!(entry.Key is string keyStr))
                    {
                        throw OneSayException.InvalidInput(
                            "Canonical JSON object keys must be strings.",
                            OneSayErrorCode.ConsentRequestMismatch);
                    }
                    entries.Add(new KeyValuePair<byte[], KeyValuePair<string, object?>>(
                        EncodeKeyUtf8(keyStr),
                        new KeyValuePair<string, object?>(keyStr, entry.Value)));
                }
                entries.Sort((l, r) => CompareUtf8Bytes(l.Key, r.Key));
                sb.Append('{');
                for (int i = 0; i < entries.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    EscapeString(entries[i].Value.Key, sb);
                    sb.Append(':');
                    EncodeObject(entries[i].Value.Value, sb, allowNegativeOrFloating);
                }
                sb.Append('}');
                return;
            }
            if (value is IEnumerable enumerable && !(value is byte[]))
            {
                sb.Append('[');
                bool first = true;
                foreach (object? item in enumerable)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    EncodeObject(item, sb, allowNegativeOrFloating);
                }
                sb.Append(']');
                return;
            }

            throw OneSayException.InvalidInput(
                $"Unsupported value type '{value.GetType().Name}' for canonical JSON serialization.",
                OneSayErrorCode.ConsentRequestMismatch);
        }

        private static void EncodeStringObjectMap(
            IEnumerable<KeyValuePair<string, object?>> map,
            StringBuilder sb,
            bool allowNegativeOrFloating)
        {
            var entries = new List<KeyValuePair<byte[], KeyValuePair<string, object?>>>();
            foreach (KeyValuePair<string, object?> kvp in map)
            {
                if (kvp.Key is null)
                {
                    throw OneSayException.InvalidInput(
                        "Canonical JSON object keys must be non-null strings.",
                        OneSayErrorCode.ConsentRequestMismatch);
                }
                entries.Add(new KeyValuePair<byte[], KeyValuePair<string, object?>>(EncodeKeyUtf8(kvp.Key), kvp));
            }
            entries.Sort((l, r) => CompareUtf8Bytes(l.Key, r.Key));
            sb.Append('{');
            for (int i = 0; i < entries.Count; i++)
            {
                if (i > 0) sb.Append(',');
                EscapeString(entries[i].Value.Key, sb);
                sb.Append(':');
                EncodeObject(entries[i].Value.Value, sb, allowNegativeOrFloating);
            }
            sb.Append('}');
        }

        private static void EncodeInteger(long val, StringBuilder sb, bool allowNegativeOrFloating)
        {
            if (!allowNegativeOrFloating && (val < 0 || val > MaxSafeInteger))
            {
                throw OneSayException.InvalidInput(
                    "Canonical Consent JSON requires non-negative safe integers.",
                    OneSayErrorCode.ConsentRequestMismatch);
            }
            sb.Append(val.ToString(CultureInfo.InvariantCulture));
        }

        private static void EncodeDouble(double val, StringBuilder sb, bool allowNegativeOrFloating)
        {
            if (double.IsNaN(val) || double.IsInfinity(val))
            {
                throw OneSayException.InvalidInput(
                    "Canonical JSON does not permit NaN or infinite numbers.",
                    OneSayErrorCode.ConsentRequestMismatch);
            }
            bool isNegativeZero = val == 0.0 && BitConverter.DoubleToInt64Bits(val) < 0;
            if (!allowNegativeOrFloating)
            {
                if (isNegativeZero || val < 0.0 || val > MaxSafeInteger || Math.Truncate(val) != val)
                {
                    throw OneSayException.InvalidInput(
                        "Canonical Consent JSON requires non-negative safe integers.",
                        OneSayErrorCode.ConsentRequestMismatch);
                }
                sb.Append(((long)val).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (val == 0.0)
            {
                sb.Append('0');
            }
            else if (Math.Truncate(val) == val && Math.Abs(val) <= MaxSafeInteger)
            {
                sb.Append(((long)val).ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append(JsonSerializer.Serialize(val));
            }
        }

        private static void EncodeRawJsonNumber(string raw, StringBuilder sb, bool allowNegativeOrFloating)
        {
            if (!allowNegativeOrFloating)
            {
                if (raw.IndexOf('-') >= 0
                    || raw.IndexOf('.') >= 0
                    || raw.IndexOf('e') >= 0
                    || raw.IndexOf('E') >= 0)
                {
                    throw OneSayException.InvalidInput(
                        "Canonical Consent JSON requires non-negative safe integers without decimals or exponents.",
                        OneSayErrorCode.ConsentRequestMismatch);
                }
                if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out long val)
                    || val < 0
                    || val > MaxSafeInteger)
                {
                    throw OneSayException.InvalidInput(
                        "Canonical Consent JSON integer is outside the safe range 0..9007199254740991.",
                        OneSayErrorCode.ConsentRequestMismatch);
                }
                sb.Append(val.ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (string.Equals(raw, "-0", StringComparison.Ordinal))
            {
                sb.Append('0');
                return;
            }
            if (raw.IndexOf('.') < 0 && raw.IndexOf('e') < 0 && raw.IndexOf('E') < 0)
            {
                if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long lval))
                {
                    sb.Append(lval.ToString(CultureInfo.InvariantCulture));
                    return;
                }
            }
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double dval))
            {
                throw OneSayException.InvalidInput(
                    "Invalid JSON number for canonical serialization.",
                    OneSayErrorCode.ConsentRequestMismatch);
            }
            EncodeDouble(dval, sb, allowNegativeOrFloating: true);
        }

        private static byte[] EncodeKeyUtf8(string key)
        {
            ValidateNoUnpairedSurrogates(key);
            try
            {
                return StrictUtf8.GetBytes(key);
            }
            catch (EncoderFallbackException ex)
            {
                throw OneSayException.InvalidInput(
                    "Canonical JSON object key contains unpaired surrogate code points.",
                    OneSayErrorCode.ConsentRequestMismatch,
                    ex);
            }
        }

        private static void ValidateNoUnpairedSurrogates(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (char.IsHighSurrogate(ch))
                {
                    if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                    {
                        throw OneSayException.InvalidInput(
                            "Canonical JSON does not permit unpaired UTF-16 surrogate code points.",
                            OneSayErrorCode.ConsentRequestMismatch);
                    }
                    i++;
                }
                else if (char.IsLowSurrogate(ch))
                {
                    throw OneSayException.InvalidInput(
                        "Canonical JSON does not permit unpaired UTF-16 surrogate code points.",
                        OneSayErrorCode.ConsentRequestMismatch);
                }
            }
        }

        private static void EscapeString(string text, StringBuilder sb)
        {
            sb.Append('"');
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (char.IsHighSurrogate(ch))
                {
                    if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                    {
                        throw OneSayException.InvalidInput(
                            "Canonical JSON does not permit unpaired UTF-16 surrogate code points.",
                            OneSayErrorCode.ConsentRequestMismatch);
                    }
                    sb.Append(ch);
                    sb.Append(text[i + 1]);
                    i++;
                    continue;
                }
                if (char.IsLowSurrogate(ch))
                {
                    throw OneSayException.InvalidInput(
                        "Canonical JSON does not permit unpaired UTF-16 surrogate code points.",
                        OneSayErrorCode.ConsentRequestMismatch);
                }

                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '<': sb.Append("\\u003c"); break;
                    case '>': sb.Append("\\u003e"); break;
                    case '&': sb.Append("\\u0026"); break;
                    case '\u2028': sb.Append("\\u2028"); break;
                    case '\u2029': sb.Append("\\u2029"); break;
                    default:
                        if (ch < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private static int CompareUtf8Bytes(byte[] left, byte[] right)
        {
            int minLen = Math.Min(left.Length, right.Length);
            for (int i = 0; i < minLen; i++)
            {
                if (left[i] != right[i])
                {
                    return left[i] < right[i] ? -1 : 1;
                }
            }
            if (left.Length == right.Length)
            {
                return 0;
            }
            return left.Length < right.Length ? -1 : 1;
        }

        internal static string ToLowerHex(byte[] bytes)
        {
            const string hexChars = "0123456789abcdef";
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                chars[i * 2] = hexChars[b >> 4];
                chars[(i * 2) + 1] = hexChars[b & 0x0F];
            }
            return new string(chars);
        }
    }

    /// <summary>Canonical OneSay Consent SHA-256 digest helper.</summary>
    public static class OneSayConsentDigest
    {
        public const string DomainPrefix = "onesay.consent.action.v1\n";

        public static string ComputeDigest(JsonElement value, string domainPrefix = DomainPrefix)
        {
            string canonical = OneSayCanonicalJson.Canonicalize(value, allowNegativeOrFloating: false);
            return ComputeDigestFromCanonicalJson(canonical, domainPrefix);
        }

        public static string ComputeDigest(object? value, string domainPrefix = DomainPrefix)
        {
            string canonical = OneSayCanonicalJson.Canonicalize(value, allowNegativeOrFloating: false);
            return ComputeDigestFromCanonicalJson(canonical, domainPrefix);
        }

        public static string ComputeDigestFromJson(string rawJson, string domainPrefix = DomainPrefix)
        {
            string canonical = OneSayCanonicalJson.CanonicalizeJson(rawJson, allowNegativeOrFloating: false);
            return ComputeDigestFromCanonicalJson(canonical, domainPrefix);
        }

        public static string ComputeDigestFromCanonicalJson(string canonicalJson, string domainPrefix = DomainPrefix)
        {
            if (canonicalJson is null)
            {
                throw new ArgumentNullException(nameof(canonicalJson));
            }
            if (domainPrefix is null)
            {
                throw new ArgumentNullException(nameof(domainPrefix));
            }
            return OneSayCanonicalJson.Sha256Hex(domainPrefix + canonicalJson);
        }
    }

    /// <summary>Canonical 64-bit signed integer string Authority Revision validator and comparator.</summary>
    public static class OneSayAuthorityRevision
    {
        public const long MaxAuthorityRevision = 9223372036854775807L;

        public static long Parse(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                throw OneSayException.InvalidInput("Authority revision must be a non-empty decimal string.");
            }
            if (value.Length > 19)
            {
                throw OneSayException.InvalidInput("Authority revision exceeds 64-bit signed integer range.");
            }
            char first = value[0];
            if (first < '1' || first > '9')
            {
                throw OneSayException.InvalidInput("Authority revision must start with ASCII digit 1..9 with no leading zeros.");
            }
            for (int i = 1; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch < '0' || ch > '9')
                {
                    throw OneSayException.InvalidInput("Authority revision must contain ASCII digits 0..9 only.");
                }
            }
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)
                || parsed < 1)
            {
                throw OneSayException.InvalidInput("Authority revision exceeds 64-bit signed integer maximum.");
            }
            return parsed;
        }

        public static bool IsValid(string? value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 19)
            {
                return false;
            }
            char first = value[0];
            if (first < '1' || first > '9')
            {
                return false;
            }
            for (int i = 1; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch < '0' || ch > '9')
                {
                    return false;
                }
            }
            return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) && parsed >= 1;
        }

        public static int Compare(string? left, string? right)
        {
            long lhs = Parse(left);
            long rhs = Parse(right);
            if (lhs < rhs) return -1;
            if (lhs > rhs) return 1;
            return 0;
        }

        public static string ParseJsonWire(string? rawJson)
        {
            if (rawJson is null)
            {
                throw OneSayException.InvalidInput("Authority revision JSON wire payload must be a string.");
            }
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(
                    rawJson,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                    }))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.String)
                    {
                        throw OneSayException.InvalidInput("Authority revision wire payload must decode to a JSON string.");
                    }
                    string? decoded = doc.RootElement.GetString();
                    if (decoded is null)
                    {
                        throw OneSayException.InvalidInput("Authority revision wire payload must decode to a JSON string.");
                    }
                    for (int i = 0; i < decoded.Length; i++)
                    {
                        if (char.IsSurrogate(decoded[i]))
                        {
                            throw OneSayException.InvalidInput("Authority revision wire string contains a surrogate.");
                        }
                    }
                    long parsed = Parse(decoded);
                    return parsed.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch (OneSayException)
            {
                throw;
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException || ex is InvalidOperationException || ex is EncoderFallbackException)
            {
                throw OneSayException.InvalidInput($"Authority revision wire payload is not valid JSON: {ex.Message}", innerException: ex);
            }
        }
    }
}
