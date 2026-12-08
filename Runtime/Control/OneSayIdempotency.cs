#nullable enable

using System;
using System.Globalization;
using System.Text;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Control
{
    /// <summary>Canonical HTTP Idempotency-Key validation and generation helpers.</summary>
    public static class OneSayIdempotency
    {
        public const int MinLength = 8;
        public const int MaxLength = 255;

        /// <summary>Returns true when <paramref name="key"/> satisfies OpenAPI IdempotencyKey schema (8..255 ASCII [A-Za-z0-9._:-]).</summary>
        public static bool IsValidIdempotencyKey(string? key)
        {
            if (key is null)
            {
                return false;
            }
            if (key.Length < MinLength || key.Length > MaxLength)
            {
                return false;
            }
            for (int i = 0; i < key.Length; i++)
            {
                char ch = key[i];
                bool ok = (ch >= '0' && ch <= '9')
                    || (ch >= 'A' && ch <= 'Z')
                    || (ch >= 'a' && ch <= 'z')
                    || ch == '.'
                    || ch == '_'
                    || ch == ':'
                    || ch == '-';
                if (!ok)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Validates an Idempotency-Key or throws a non-retryable <see cref="OneSayException"/>.</summary>
        public static string ValidateIdempotencyKey(string? key)
        {
            if (!IsValidIdempotencyKey(key) || key is null)
            {
                throw OneSayException.InvalidInput(
                    $"{OneSaySpecMetadata.IdempotencyKeyHeader} must be {MinLength}..{MaxLength} ASCII characters matching [A-Za-z0-9._:-]+.");
            }
            return key;
        }

        /// <summary>Generates a fresh RFC 4122 UUID-backed idempotency key that satisfies canonical validation.</summary>
        public static string GenerateIdempotencyKey(string prefix = "onesay")
        {
            var sb = new StringBuilder(32);
            if (!string.IsNullOrEmpty(prefix))
            {
                for (int i = 0; i < prefix.Length && sb.Length < 32; i++)
                {
                    char ch = prefix[i];
                    if ((ch >= '0' && ch <= '9')
                        || (ch >= 'A' && ch <= 'Z')
                        || (ch >= 'a' && ch <= 'z')
                        || ch == '-'
                        || ch == '_')
                    {
                        sb.Append(ch);
                    }
                }
            }
            string resolvedPrefix = sb.Length > 0 ? sb.ToString() : "onesay";
            return resolvedPrefix + "-" + Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);
        }

        /// <summary>Derives the deterministic room-preparation retry key &lt;baseKey&gt;:ready-&lt;attempt&gt; for HTTP 202 polling.</summary>
        public static string DeriveRoomPreparationKey(string baseKey, int attempt)
        {
            string validBase = ValidateIdempotencyKey(baseKey);
            if (attempt < 1)
            {
                throw OneSayException.InvalidInput("Room preparation attempt number must be an integer >= 1.");
            }
            string derived = validBase + ":ready-" + attempt.ToString(CultureInfo.InvariantCulture);
            return ValidateIdempotencyKey(derived);
        }
    }
}
