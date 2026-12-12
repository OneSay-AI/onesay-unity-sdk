#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Rtc
{
    /// <summary>Sink installing per-participant 32-byte media keys into upstream LiveKit's key provider.</summary>
    public interface IOneSayMediaKeySink
    {
        Task InstallMediaKeyAsync(
            byte[] keyData,
            string participantIdentity,
            int keyIndex,
            CancellationToken cancellationToken = default);

        Task ActivateSenderKeyIndexAsync(
            int keyIndex,
            string participantIdentity,
            CancellationToken cancellationToken = default);
    }

    /// <summary>Non-fatal polling error reported while existing installed keys remain active.</summary>
    public sealed class OneSayE2eeKeyPollErrorEvent
    {
        public OneSayE2eeKeyPollErrorEvent(OneSayException error, bool retainedExistingKeys = true)
        {
            Error = error ?? throw new ArgumentNullException(nameof(error));
            RetainedExistingKeys = retainedExistingKeys;
        }

        public OneSayException Error { get; }
        public bool RetainedExistingKeys { get; }
    }

    /// <summary>
    /// Opt-in 15-second E2EE media-key poller (GET /v1/rtc/connections/{id}/media-keys) with pure .NET BCL
    /// RFC 5869 HKDF-SHA256 derivation.
    /// Installs receiver keys first, preloads future sender epochs before current active sender epochs,
    /// hands copied key bytes to the sink while zeroing temporary buffers, checks stopped after every await
    /// to prevent timer leaks, and retains installed keys on transient HTTP/429 errors without dropping calls.
    /// </summary>
    public sealed class OneSayE2eeKeyPoller : IDisposable
    {
        public const double DefaultPollIntervalSeconds = 15.0;
        public const int MediaKeyByteLength = 32;
        public const int KeyringSize = 16;

        private readonly string _connectionId;
        private readonly long _connectionGeneration;
        private readonly Func<CancellationToken, Task<RTCMediaKeysResource>> _fetchKeys;
        private readonly IOneSayMediaKeySink _sink;
        private readonly TimeSpan _pollInterval;
        private readonly Action<OneSayE2eeKeyPollErrorEvent>? _onError;
        private readonly Func<TimeSpan, CancellationToken, Task> _sleepAsync;
        private readonly Func<DateTimeOffset> _nowProvider;

        private readonly object _gate = new object();
        private readonly HashSet<KeyIdentityEpoch> _installedKeys = new HashSet<KeyIdentityEpoch>();
        private byte[]? _hkdfSalt;
        private byte[]? _hkdfInfo;
        private CancellationTokenSource? _lifecycleCts;
        private CancellationTokenSource? _pendingActivationCts;
        private long? _pendingActivationEpoch;
        private Task? _pollTask;
        private bool _stopped;
        private int _consecutiveFailureCount;
        private int _successfulPollCount;
        private long? _activeSenderEpoch;
        private int? _activeSenderKeyIndex;

        public OneSayE2eeKeyPoller(
            string connectionId,
            long connectionGeneration,
            Func<CancellationToken, Task<RTCMediaKeysResource>> fetchKeys,
            IOneSayMediaKeySink sink,
            double pollIntervalSeconds = DefaultPollIntervalSeconds,
            Action<OneSayE2eeKeyPollErrorEvent>? onError = null,
            Func<TimeSpan, CancellationToken, Task>? sleepAsync = null,
            Func<DateTimeOffset>? nowProvider = null,
            byte[]? hkdfSalt = null,
            byte[]? hkdfInfo = null)
        {
            if (string.IsNullOrEmpty(connectionId))
            {
                throw OneSayException.InvalidInput("connectionId must not be empty.");
            }
            _connectionId = connectionId;
            _connectionGeneration = connectionGeneration;
            _fetchKeys = fetchKeys ?? throw new ArgumentNullException(nameof(fetchKeys));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            double clampedInterval = Math.Max(pollIntervalSeconds, 0.05);
            _pollInterval = TimeSpan.FromSeconds(clampedInterval);
            _onError = onError;
            _sleepAsync = sleepAsync ?? ((delay, ct) => Task.Delay(delay, ct));
            _nowProvider = nowProvider ?? (() => DateTimeOffset.UtcNow);
            _hkdfSalt = hkdfSalt is not null ? (byte[])hkdfSalt.Clone() : null;
            _hkdfInfo = hkdfInfo is not null ? (byte[])hkdfInfo.Clone() : null;
        }

        public static OneSayE2eeKeyPoller FromControl(
            OneSayControlClient control,
            string connectionId,
            long connectionGeneration,
            IOneSayMediaKeySink sink,
            double pollIntervalSeconds = DefaultPollIntervalSeconds,
            Action<OneSayE2eeKeyPollErrorEvent>? onError = null,
            byte[]? hkdfSalt = null,
            byte[]? hkdfInfo = null)
        {
            if (control is null)
            {
                throw new ArgumentNullException(nameof(control));
            }
            return new OneSayE2eeKeyPoller(
                connectionId: connectionId,
                connectionGeneration: connectionGeneration,
                fetchKeys: async ct =>
                {
                    OneSayResponse<RTCMediaKeysResource> resp = await control.GetRtcMediaKeysAsync(
                        connectionId,
                        cancellationToken: ct).ConfigureAwait(false);
                    return resp.Value;
                },
                sink: sink,
                pollIntervalSeconds: pollIntervalSeconds,
                onError: onError,
                hkdfSalt: hkdfSalt,
                hkdfInfo: hkdfInfo);
        }

        /// <summary>Derives key material using RFC 5869 HKDF-SHA256 built strictly on .NET BCL HMACSHA256.</summary>
        public static byte[] DeriveHkdfSha256(
            byte[] ikm,
            int length = MediaKeyByteLength,
            byte[]? salt = null,
            byte[]? info = null)
        {
            if (ikm is null || ikm.Length == 0)
            {
                throw OneSayException.InvalidInput("HKDF input keying material must not be empty.");
            }
            if (length < 1 || length > 255 * 32)
            {
                throw OneSayException.InvalidInput("HKDF-SHA256 output length must be between 1 and 8160 bytes.");
            }

            byte[] effectiveSalt = salt is not null && salt.Length > 0 ? salt : new byte[32];
            byte[] effectiveInfo = info ?? Array.Empty<byte>();
            byte[] prk = Array.Empty<byte>();
            byte[]? previousBlock = null;
            var okm = new byte[length];
            try
            {
                using (var extractHmac = new HMACSHA256(effectiveSalt))
                {
                    prk = extractHmac.ComputeHash(ikm);
                }

                int offset = 0;
                byte counter = 1;
                using (var expandHmac = new HMACSHA256(prk))
                {
                    while (offset < length)
                    {
                        int prevLen = previousBlock is null ? 0 : previousBlock.Length;
                        var input = new byte[prevLen + effectiveInfo.Length + 1];
                        try
                        {
                            if (previousBlock is not null)
                            {
                                Buffer.BlockCopy(previousBlock, 0, input, 0, prevLen);
                            }
                            if (effectiveInfo.Length > 0)
                            {
                                Buffer.BlockCopy(effectiveInfo, 0, input, prevLen, effectiveInfo.Length);
                            }
                            input[input.Length - 1] = counter;

                            byte[] nextBlock = expandHmac.ComputeHash(input);
                            if (previousBlock is not null)
                            {
                                CryptographicOperations.ZeroMemory(previousBlock);
                            }
                            previousBlock = nextBlock;

                            int toCopy = Math.Min(nextBlock.Length, length - offset);
                            Buffer.BlockCopy(nextBlock, 0, okm, offset, toCopy);
                            offset += toCopy;
                            counter++;
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(input);
                        }
                    }
                }
                return okm;
            }
            finally
            {
                if (prk.Length > 0)
                {
                    CryptographicOperations.ZeroMemory(prk);
                }
                if (previousBlock is not null)
                {
                    CryptographicOperations.ZeroMemory(previousBlock);
                }
            }
        }

        public int InstalledKeyCount
        {
            get
            {
                lock (_gate)
                {
                    return _installedKeys.Count;
                }
            }
        }

        public bool IsStopped
        {
            get
            {
                lock (_gate)
                {
                    return _stopped;
                }
            }
        }

        public int ConsecutiveFailureCount
        {
            get
            {
                lock (_gate)
                {
                    return _consecutiveFailureCount;
                }
            }
        }

        public int SuccessfulPollCount
        {
            get
            {
                lock (_gate)
                {
                    return _successfulPollCount;
                }
            }
        }

        public long? ActiveSenderEpoch
        {
            get
            {
                lock (_gate)
                {
                    return _activeSenderEpoch;
                }
            }
        }

        public int? ActiveSenderKeyIndex
        {
            get
            {
                lock (_gate)
                {
                    return _activeSenderKeyIndex;
                }
            }
        }

        /// <summary>Performs one media-key fetch; on transient failure retains installed keys and notifies onError.</summary>
        public async Task<bool> RefreshOnceAsync(CancellationToken cancellationToken = default)
        {
            CancellationTokenSource linked;
            CancellationToken linkedToken;
            lock (_gate)
            {
                if (_stopped)
                {
                    return false;
                }
                if (_lifecycleCts is null)
                {
                    _lifecycleCts = new CancellationTokenSource();
                }
                linked = CancellationTokenSource.CreateLinkedTokenSource(_lifecycleCts.Token, cancellationToken);
                linkedToken = linked.Token;
            }

            using (linked)
            {
                try
                {
                    RTCMediaKeysResource resource = await _fetchKeys(linkedToken).ConfigureAwait(false);
                    if (IsStopped)
                    {
                        return false;
                    }
                    await ApplyResourceAsync(resource, linkedToken).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (_stopped)
                        {
                            return false;
                        }
                        _consecutiveFailureCount = 0;
                        _successfulPollCount++;
                    }
                    return true;
                }
                catch (OperationCanceledException) when (IsStopped || cancellationToken.IsCancellationRequested)
                {
                    return false;
                }
                catch (ObjectDisposedException) when (IsStopped)
                {
                    return false;
                }
                catch (Exception ex)
                {
                    lock (_gate)
                    {
                        if (_stopped)
                        {
                            return false;
                        }
                        _consecutiveFailureCount++;
                    }
                    OneSayException err = ex as OneSayException
                        ?? OneSayException.NetworkUnavailable(
                            $"E2EE media key refresh failed: {ex.Message}",
                            retryable: true,
                            innerException: ex);
                    _onError?.Invoke(new OneSayE2eeKeyPollErrorEvent(err, retainedExistingKeys: true));
                    return false;
                }
            }
        }

        /// <summary>Starts background polling every configured interval (default 15 seconds).</summary>
        public void Start(bool immediateRefresh = true)
        {
            CancellationToken loopToken;
            lock (_gate)
            {
                if (_stopped || _pollTask is not null)
                {
                    return;
                }
                if (_lifecycleCts is null)
                {
                    _lifecycleCts = new CancellationTokenSource();
                }
                loopToken = _lifecycleCts.Token;
                _pollTask = Task.Run(() => PollLoopAsync(immediateRefresh, loopToken));
            }
        }

        /// <summary>Stops polling, cancels any pending sender rotation timer, and clears internal tracking state.</summary>
        public void Stop()
        {
            CancellationTokenSource? lifeCts;
            CancellationTokenSource? actCts;
            lock (_gate)
            {
                _stopped = true;
                lifeCts = _lifecycleCts;
                _lifecycleCts = null;
                actCts = _pendingActivationCts;
                _pendingActivationCts = null;
                _pendingActivationEpoch = null;
                _pollTask = null;
                _activeSenderEpoch = null;
                _activeSenderKeyIndex = null;
                _installedKeys.Clear();
                if (_hkdfSalt is not null)
                {
                    CryptographicOperations.ZeroMemory(_hkdfSalt);
                    _hkdfSalt = null;
                }
                if (_hkdfInfo is not null)
                {
                    CryptographicOperations.ZeroMemory(_hkdfInfo);
                    _hkdfInfo = null;
                }
            }

            CancelAndDispose(actCts);
            CancelAndDispose(lifeCts);
        }

        public void Dispose()
        {
            Stop();
        }

        private async Task PollLoopAsync(bool immediateRefresh, CancellationToken token)
        {
            if (immediateRefresh && !IsStopped)
            {
                await RefreshOnceAsync(token).ConfigureAwait(false);
            }
            while (!IsStopped && !token.IsCancellationRequested)
            {
                try
                {
                    await _sleepAsync(_pollInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                if (IsStopped || token.IsCancellationRequested)
                {
                    break;
                }
                await RefreshOnceAsync(token).ConfigureAwait(false);
            }
        }

        private async Task ApplyResourceAsync(RTCMediaKeysResource resource, CancellationToken cancellationToken)
        {
            if (!string.Equals(resource.ConnectionId, _connectionId, StringComparison.Ordinal)
                || resource.ConnectionGeneration != _connectionGeneration
                || !string.Equals(resource.MediaEncryption, "e2ee", StringComparison.Ordinal))
            {
                throw OneSayException.ResponseInvalid(
                    "RTC media key response does not match the active E2EE connection.",
                    errorType: "sdk.rtc_encryption");
            }

            var validatedReceivers = new List<ValidatedKeyEntry>();
            for (int i = 0; i < resource.Receivers.Count; i++)
            {
                RTCMediaKeyReceiver receiver = resource.Receivers[i];
                validatedReceivers.AddRange(ValidateEntries(receiver.Keys ?? System.Array.Empty<RTCMediaKeyEntry>(), receiver.PublisherIdentity));
            }

            var validatedSender = new List<ValidatedKeyEntry>();
            if (resource.Sender is not null)
            {
                validatedSender.AddRange(ValidateEntries(resource.Sender.Keys ?? System.Array.Empty<RTCMediaKeyEntry>(), resource.Sender.PublisherIdentity));
                validatedSender.Sort((l, r) => l.Epoch.CompareTo(r.Epoch));
            }

            // 1. Install receiver keys first so decryption is ready before sender rotation.
            for (int i = 0; i < validatedReceivers.Count; i++)
            {
                if (IsStopped) return;
                await InstallIfNeededAsync(validatedReceivers[i], cancellationToken).ConfigureAwait(false);
                if (IsStopped) return;
            }

            if (validatedSender.Count == 0)
            {
                return;
            }

            DateTimeOffset currentTime = _nowProvider();
            var eligibleSender = new List<ValidatedKeyEntry>();
            var futureSender = new List<ValidatedKeyEntry>();
            for (int i = 0; i < validatedSender.Count; i++)
            {
                ValidatedKeyEntry entry = validatedSender[i];
                if (entry.StartsAt > currentTime)
                {
                    futureSender.Add(entry);
                }
                else
                {
                    eligibleSender.Add(entry);
                }
            }

            // 2. Preload future sender epochs BEFORE installing the current active epoch.
            for (int i = 0; i < futureSender.Count; i++)
            {
                if (IsStopped) return;
                await InstallIfNeededAsync(futureSender[i], cancellationToken).ConfigureAwait(false);
                if (IsStopped) return;
            }

            for (int i = 0; i < eligibleSender.Count; i++)
            {
                if (IsStopped) return;
                await InstallIfNeededAsync(eligibleSender[i], cancellationToken).ConfigureAwait(false);
                if (IsStopped) return;
            }

            long? currentActiveEpoch = ActiveSenderEpoch;
            ValidatedKeyEntry? chosenActive = null;
            if (eligibleSender.Count > 0)
            {
                chosenActive = eligibleSender[eligibleSender.Count - 1];
            }
            else if (!currentActiveEpoch.HasValue)
            {
                chosenActive = validatedSender[0];
            }

            if (chosenActive is not null
                && (!currentActiveEpoch.HasValue || chosenActive.Epoch > currentActiveEpoch.Value))
            {
                if (IsStopped) return;
                await _sink.ActivateSenderKeyIndexAsync(
                    chosenActive.KeyIndex,
                    chosenActive.Identity,
                    cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_stopped) return;
                    if (!_activeSenderEpoch.HasValue || chosenActive.Epoch > _activeSenderEpoch.Value)
                    {
                        _activeSenderEpoch = chosenActive.Epoch;
                        _activeSenderKeyIndex = chosenActive.KeyIndex;
                    }
                    currentActiveEpoch = _activeSenderEpoch;
                }
            }

            ValidatedKeyEntry? nextFuture = null;
            for (int i = 0; i < futureSender.Count; i++)
            {
                ValidatedKeyEntry item = futureSender[i];
                if (!currentActiveEpoch.HasValue || item.Epoch > currentActiveEpoch.Value)
                {
                    nextFuture = item;
                    break;
                }
            }

            if (nextFuture is not null)
            {
                ScheduleSenderActivation(nextFuture, currentTime);
            }
            else
            {
                CancelPendingActivation();
            }
        }

        private void ScheduleSenderActivation(ValidatedKeyEntry entry, DateTimeOffset currentTime)
        {
            CancellationTokenSource? previousCts = null;
            CancellationTokenSource newCts;
            CancellationToken actToken;
            lock (_gate)
            {
                if (_stopped)
                {
                    return;
                }
                if (_pendingActivationEpoch == entry.Epoch && _pendingActivationCts is not null)
                {
                    return;
                }
                previousCts = _pendingActivationCts;
                newCts = _lifecycleCts is not null
                    ? CancellationTokenSource.CreateLinkedTokenSource(_lifecycleCts.Token)
                    : new CancellationTokenSource();
                actToken = newCts.Token;
                _pendingActivationCts = newCts;
                _pendingActivationEpoch = entry.Epoch;
            }

            CancelAndDispose(previousCts);

            double delaySeconds = Math.Min(Math.Max((entry.StartsAt - currentTime).TotalSeconds, 0.0), 3600.0);
            TimeSpan delay = TimeSpan.FromSeconds(delaySeconds);

            Task.Run(async () =>
            {
                try
                {
                    if (delay > TimeSpan.Zero)
                    {
                        await _sleepAsync(delay, actToken).ConfigureAwait(false);
                    }
                    if (IsStopped || actToken.IsCancellationRequested)
                    {
                        return;
                    }
                    await ActivateScheduledSenderKeyAsync(entry.Epoch, entry.KeyIndex, entry.Identity, actToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    bool shouldDispose = false;
                    lock (_gate)
                    {
                        if (ReferenceEquals(_pendingActivationCts, newCts))
                        {
                            _pendingActivationCts = null;
                            _pendingActivationEpoch = null;
                            shouldDispose = true;
                        }
                    }
                    if (shouldDispose)
                    {
                        CancelAndDispose(newCts);
                    }
                }
            });
        }

        private async Task ActivateScheduledSenderKeyAsync(
            long epoch,
            int keyIndex,
            string identity,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_stopped) return;
                if (!_installedKeys.Contains(new KeyIdentityEpoch(identity, epoch))) return;
                if (_activeSenderEpoch.HasValue && epoch <= _activeSenderEpoch.Value) return;
            }
            try
            {
                await _sink.ActivateSenderKeyIndexAsync(keyIndex, identity, cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_stopped) return;
                    if (!_activeSenderEpoch.HasValue || epoch > _activeSenderEpoch.Value)
                    {
                        _activeSenderEpoch = epoch;
                        _activeSenderKeyIndex = keyIndex;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (IsStopped) return;
                OneSayException err = ex as OneSayException
                    ?? OneSayException.ResponseInvalid(
                        $"Failed to activate scheduled E2EE sender key index {keyIndex}: {ex.Message}",
                        errorType: "sdk.rtc_encryption",
                        innerException: ex);
                _onError?.Invoke(new OneSayE2eeKeyPollErrorEvent(err, retainedExistingKeys: true));
            }
        }

        private void CancelPendingActivation()
        {
            CancellationTokenSource? actCts;
            lock (_gate)
            {
                actCts = _pendingActivationCts;
                _pendingActivationCts = null;
                _pendingActivationEpoch = null;
            }
            CancelAndDispose(actCts);
        }

        private List<ValidatedKeyEntry> ValidateEntries(
            IReadOnlyList<RTCMediaKeyEntry> entries,
            string identity)
        {
            if (string.IsNullOrEmpty(identity))
            {
                throw OneSayException.ResponseInvalid(
                    "RTC media key publisher identity must not be empty.",
                    errorType: "sdk.rtc_encryption");
            }
            var validated = new List<ValidatedKeyEntry>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
            {
                RTCMediaKeyEntry entry = entries[i];
                if (entry.Epoch < 0)
                {
                    throw OneSayException.ResponseInvalid(
                        $"RTC media key epoch {entry.Epoch} must be non-negative.",
                        errorType: "sdk.rtc_encryption");
                }
                if (entry.KeyIndex < 0 || entry.KeyIndex >= KeyringSize)
                {
                    throw OneSayException.ResponseInvalid(
                        $"RTC media key index {entry.KeyIndex} is outside 0..<{KeyringSize}.",
                        errorType: "sdk.rtc_encryption");
                }
                int expectedIndex = (int)(entry.Epoch % KeyringSize);
                if (entry.KeyIndex != expectedIndex)
                {
                    throw OneSayException.ResponseInvalid(
                        $"RTC media key index {entry.KeyIndex} does not match epoch % {KeyringSize} ({expectedIndex}).",
                        errorType: "sdk.rtc_encryption");
                }
                if (!TryParseIso8601Utc(entry.StartsAt, out DateTimeOffset startsAt)
                    || !TryParseIso8601Utc(entry.EndsAt, out DateTimeOffset endsAt)
                    || endsAt <= startsAt)
                {
                    throw OneSayException.ResponseInvalid(
                        "RTC media key entry has an invalid starts_at / ends_at schedule window.",
                        errorType: "sdk.rtc_encryption");
                }

                byte[] decoded;
                try
                {
                    decoded = Convert.FromBase64String(entry.Key);
                }
                catch (FormatException ex)
                {
                    throw OneSayException.ResponseInvalid(
                        "RTC media key material is not valid Base64.",
                        errorType: "sdk.rtc_encryption",
                        innerException: ex);
                }
                int byteLen = decoded.Length;
                CryptographicOperations.ZeroMemory(decoded);
                if (byteLen != MediaKeyByteLength)
                {
                    throw OneSayException.ResponseInvalid(
                        $"RTC media key material must decode to {MediaKeyByteLength} bytes.",
                        errorType: "sdk.rtc_encryption");
                }

                validated.Add(new ValidatedKeyEntry(identity, entry.Epoch, entry.KeyIndex, startsAt, entry.Key));
            }
            return validated;
        }

        private async Task InstallIfNeededAsync(ValidatedKeyEntry entry, CancellationToken cancellationToken)
        {
            var keyId = new KeyIdentityEpoch(entry.Identity, entry.Epoch);
            byte[]? saltCopy;
            byte[]? infoCopy;
            lock (_gate)
            {
                if (_stopped || _installedKeys.Contains(keyId))
                {
                    return;
                }
                saltCopy = _hkdfSalt is not null ? (byte[])_hkdfSalt.Clone() : null;
                infoCopy = _hkdfInfo is not null ? (byte[])_hkdfInfo.Clone() : null;
            }

            byte[] decoded = Convert.FromBase64String(entry.EncodedKey);
            byte[]? derived = null;
            try
            {
                if (decoded.Length != MediaKeyByteLength)
                {
                    throw OneSayException.ResponseInvalid(
                        $"RTC media key material must decode to {MediaKeyByteLength} bytes.",
                        errorType: "sdk.rtc_encryption");
                }

                byte[] sinkCopy;
                if (saltCopy is not null || infoCopy is not null)
                {
                    derived = DeriveHkdfSha256(decoded, MediaKeyByteLength, saltCopy, infoCopy);
                    sinkCopy = (byte[])derived.Clone();
                }
                else
                {
                    sinkCopy = (byte[])decoded.Clone();
                }

                if (IsStopped)
                {
                    CryptographicOperations.ZeroMemory(sinkCopy);
                    return;
                }

                await _sink.InstallMediaKeyAsync(sinkCopy, entry.Identity, entry.KeyIndex, cancellationToken).ConfigureAwait(false);
                if (IsStopped)
                {
                    return;
                }
                lock (_gate)
                {
                    if (!_stopped)
                    {
                        _installedKeys.Add(keyId);
                    }
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(decoded);
                if (derived is not null)
                {
                    CryptographicOperations.ZeroMemory(derived);
                }
                if (saltCopy is not null)
                {
                    CryptographicOperations.ZeroMemory(saltCopy);
                }
                if (infoCopy is not null)
                {
                    CryptographicOperations.ZeroMemory(infoCopy);
                }
            }
        }

        private static bool TryParseIso8601Utc(string? raw, out DateTimeOffset result)
        {
            result = default;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }
            string trimmed = raw.Trim();
            bool hasTz = trimmed.EndsWith("Z", StringComparison.OrdinalIgnoreCase)
                || (trimmed.Length >= 6 && (trimmed[trimmed.Length - 6] == '+' || trimmed[trimmed.Length - 6] == '-') && trimmed[trimmed.Length - 3] == ':');
            if (!hasTz)
            {
                return false;
            }
            return DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AdjustToUniversal,
                out result);
        }

        private static void CancelAndDispose(CancellationTokenSource? cts)
        {
            if (cts is null)
            {
                return;
            }
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private readonly struct KeyIdentityEpoch : IEquatable<KeyIdentityEpoch>
        {
            public KeyIdentityEpoch(string identity, long epoch)
            {
                Identity = identity;
                Epoch = epoch;
            }

            public string Identity { get; }
            public long Epoch { get; }

            public bool Equals(KeyIdentityEpoch other)
            {
                return Epoch == other.Epoch && string.Equals(Identity, other.Identity, StringComparison.Ordinal);
            }

            public override bool Equals(object? obj) => obj is KeyIdentityEpoch other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return (StringComparer.Ordinal.GetHashCode(Identity) * 397) ^ Epoch.GetHashCode();
                }
            }
        }

        private sealed class ValidatedKeyEntry
        {
            public ValidatedKeyEntry(string identity, long epoch, int keyIndex, DateTimeOffset startsAt, string encodedKey)
            {
                Identity = identity;
                Epoch = epoch;
                KeyIndex = keyIndex;
                StartsAt = startsAt;
                EncodedKey = encodedKey;
            }

            public string Identity { get; }
            public long Epoch { get; }
            public int KeyIndex { get; }
            public DateTimeOffset StartsAt { get; }
            public string EncodedKey { get; }
        }
    }
}
