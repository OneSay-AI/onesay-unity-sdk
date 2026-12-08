#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using OneSay.Sdk.Control;

namespace OneSay.Sdk.Tests
{
    internal sealed class TestAssertionException : Exception
    {
        public TestAssertionException(string message)
            : base(message)
        {
        }
    }

    internal static class TestAssert
    {
        public static void True(bool condition, string? message = null)
        {
            if (!condition)
            {
                throw new TestAssertionException(message ?? "Expected condition to be true.");
            }
        }

        public static void False(bool condition, string? message = null)
        {
            if (condition)
            {
                throw new TestAssertionException(message ?? "Expected condition to be false.");
            }
        }

        public static void Equal<T>(T expected, T actual, string? message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new TestAssertionException(
                    (message is not null ? message + ": " : string.Empty)
                    + $"Expected '{FormatValue(expected)}', got '{FormatValue(actual)}'.");
            }
        }

        public static void NotNull(object? value, string? message = null)
        {
            if (value is null)
            {
                throw new TestAssertionException(message ?? "Expected non-null value.");
            }
        }

        public static void Null(object? value, string? message = null)
        {
            if (value is not null)
            {
                throw new TestAssertionException(message ?? $"Expected null, got '{FormatValue(value)}'.");
            }
        }

        public static void SequenceEqual<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, string? message = null)
        {
            if (expected.Count != actual.Count)
            {
                throw new TestAssertionException(
                    (message is not null ? message + ": " : string.Empty)
                    + $"Sequence length mismatch: expected {expected.Count}, got {actual.Count}.");
            }
            for (int i = 0; i < expected.Count; i++)
            {
                if (!EqualityComparer<T>.Default.Equals(expected[i], actual[i]))
                {
                    throw new TestAssertionException(
                        (message is not null ? message + ": " : string.Empty)
                        + $"Sequence element {i} mismatch: expected '{FormatValue(expected[i])}', got '{FormatValue(actual[i])}'.");
                }
            }
        }

        public static TException Throws<TException>(Action action, string? message = null)
            where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException ex)
            {
                return ex;
            }
            catch (Exception ex)
            {
                throw new TestAssertionException(
                    (message is not null ? message + ": " : string.Empty)
                    + $"Expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
            }
            throw new TestAssertionException(
                (message is not null ? message + ": " : string.Empty)
                + $"Expected {typeof(TException).Name}, but no exception was thrown.");
        }

        public static async Task<TException> ThrowsAsync<TException>(Func<Task> action, string? message = null)
            where TException : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (TException ex)
            {
                return ex;
            }
            catch (Exception ex)
            {
                throw new TestAssertionException(
                    (message is not null ? message + ": " : string.Empty)
                    + $"Expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
            }
            throw new TestAssertionException(
                (message is not null ? message + ": " : string.Empty)
                + $"Expected {typeof(TException).Name}, but no exception was thrown.");
        }

        public static string BuildSyntheticJwt(string payloadJson)
        {
            string header = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
            string payload = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
            string sig = Base64UrlEncode(Encoding.UTF8.GetBytes("synthetic-signature-bytes"));
            return header + "." + payload + "." + sig;
        }

        public static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static string FormatValue(object? value)
        {
            return value is null ? "<null>" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "<null>";
        }
    }

    internal sealed class TestSuiteRunner
    {
        private readonly List<KeyValuePair<string, Func<Task>>> _tests = new List<KeyValuePair<string, Func<Task>>>();

        public void Add(string name, Action testAction)
        {
            _tests.Add(new KeyValuePair<string, Func<Task>>(name, () =>
            {
                testAction();
                return Task.CompletedTask;
            }));
        }

        public void AddAsync(string name, Func<Task> testAction)
        {
            _tests.Add(new KeyValuePair<string, Func<Task>>(name, testAction));
        }

        public async Task<int> RunAllAsync()
        {
            int passed = 0;
            int failed = 0;
            for (int i = 0; i < _tests.Count; i++)
            {
                string name = _tests[i].Key;
                try
                {
                    await _tests[i].Value().ConfigureAwait(false);
                    passed++;
                    Console.WriteLine($"PASS {name}");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
                    Console.Error.WriteLine(ex.ToString());
                }
            }
            Console.WriteLine($"ONESAY_UNITY_TESTS_SUMMARY passed={passed} failed={failed} total={_tests.Count}");
            return failed == 0 ? 0 : 1;
        }
    }

    internal sealed class StubHttpTransport : IOneSayHttpTransport
    {
        private readonly Func<OneSayHttpRequest, System.Threading.CancellationToken, Task<OneSayHttpResponse>> _handler;

        public StubHttpTransport(Func<OneSayHttpRequest, System.Threading.CancellationToken, Task<OneSayHttpResponse>> handler)
        {
            _handler = handler;
        }

        public List<OneSayHttpRequest> CapturedRequests { get; } = new List<OneSayHttpRequest>();

        public Task<OneSayHttpResponse> SendAsync(
            OneSayHttpRequest request,
            System.Threading.CancellationToken cancellationToken = default)
        {
            CapturedRequests.Add(request);
            return _handler(request, cancellationToken);
        }
    }
}
