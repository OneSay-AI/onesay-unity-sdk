#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Rtc
{
    /// <summary>
    /// Installs per-participant 32-byte media keys into upstream LiveKit's key provider and selects the local
    /// sender's active key index. The controller zeroes <c>keyData</c> once the returned task completes, so a sink
    /// that keeps the bytes must copy them.
    /// </summary>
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

    /// <summary>
    /// E2EE media keys for one RTC connection (<c>getRTCMediaKeys</c>).
    /// Keys are read once at join (<see cref="RefreshAsync"/>) and again only on a server-origin rotation notice
    /// (reliable LiveKit data on topic <see cref="RotationTopic"/> with no sender participant), a Room reconnect,
    /// or bounded self-healing after an encryption error or a track from a publisher without keys.
    /// There is no periodic refresh and no local clock: the server decides which keys are current.
    /// Receivers are installed before the local sender, and the local sender's key index is activated last.
    /// A failed background refresh keeps the installed keys and never disconnects the Room.
    /// </summary>
    public sealed class OneSayMediaKeyController : IDisposable
    {
        public const int MediaKeyByteLength = 32;
        public const int KeyRingSize = 16;
        public const string RotationTopic = "onesay.e2ee.rotate";
        public const int MaxRetries = 5;
        public const int MaxReceivers = 64;
        public const int MaxRotationNoticeBytes = 512;

        /// <summary>One-shot backoff delays (1, 2, 4, 8, 16 and 30 seconds) for a failed background refresh.</summary>
        public static readonly IReadOnlyList<TimeSpan> BackoffDelays = new ReadOnlyCollection<TimeSpan>(new[]
        {
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(8),
            TimeSpan.FromSeconds(16),
            TimeSpan.FromSeconds(30),
        });

        private const string GenerationKeyModel = "generation";
        private const long LegacyEpochMilliseconds = 30000;
        private const long MaxSafeInteger = 9007199254740991;
        private const int IdentityLength = 32;

        private static readonly HashSet<string> NoticeReasons = new HashSet<string>(StringComparer.Ordinal)
        {
            "member_revoked",
            "permission_downgraded",
            "publisher_joined",
        };

        private readonly string _connectionId;
        private readonly string _roomId;
        private readonly long _connectionGeneration;
        private readonly Func<CancellationToken, Task<RTCMediaKeysResource>> _readKeys;
        private readonly IOneSayMediaKeySink _sink;
        private readonly Func<string?>? _localIdentity;
        private readonly Action<OneSayException>? _failed;
        private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

        private readonly object _gate = new object();
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly CancellationToken _lifetimeToken;
        private readonly Dictionary<string, long> _installedGenerations = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, SortedSet<long>> _installedLegacyEpochs = new Dictionary<string, SortedSet<long>>(StringComparer.Ordinal);
        private readonly HashSet<string> _knownPeers = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _pendingNoticeTargets = new Dictionary<string, long>(StringComparer.Ordinal);

        private Task<bool>? _inflight;
        private CancellationTokenSource? _retryDelay;
        private bool _pendingGeneralRefresh;
        private bool _observedResponse;
        private bool _hasLocalSender;
        private bool _disposed;
        private bool _reported;
        private int _consecutiveFailures;
        private int _noProgressRetries;
        private int? _activeSenderKeyIndex;
        private string? _activeSenderIdentity;
        private long _activationVersion;

        /// <param name="connectionId">The RTC connection whose keys are read.</param>
        /// <param name="roomId">The OneSay Room id that rotation notices must name.</param>
        /// <param name="connectionGeneration">The connection generation the keys must belong to.</param>
        /// <param name="readKeys">One <c>getRTCMediaKeys</c> read.</param>
        /// <param name="sink">Installs keys into upstream LiveKit.</param>
        /// <param name="localIdentity">Optional getter for this connection's LiveKit identity; used only to ignore notices about itself on a subscribe-only connection.</param>
        /// <param name="failed">Called once per failure episode (a non-retryable error or exhausted retries), possibly on a thread-pool thread; installed keys stay and the Room stays connected.</param>
        /// <param name="delayAsync">One-shot delay used for backoff; defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
        public OneSayMediaKeyController(
            string connectionId,
            string roomId,
            long connectionGeneration,
            Func<CancellationToken, Task<RTCMediaKeysResource>> readKeys,
            IOneSayMediaKeySink sink,
            Func<string?>? localIdentity = null,
            Action<OneSayException>? failed = null,
            Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
        {
            if (string.IsNullOrEmpty(connectionId))
            {
                throw OneSayException.InvalidInput("connectionId must not be empty.");
            }
            if (string.IsNullOrEmpty(roomId))
            {
                throw OneSayException.InvalidInput("roomId must not be empty.");
            }
            _connectionId = connectionId;
            _roomId = roomId;
            _connectionGeneration = connectionGeneration;
            _readKeys = readKeys ?? throw new ArgumentNullException(nameof(readKeys));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _localIdentity = localIdentity;
            _failed = failed;
            _delayAsync = delayAsync ?? ((wait, token) => Task.Delay(wait, token));
            _lifetimeToken = _lifetime.Token;
        }

        /// <summary>Creates a controller that reads keys with <see cref="OneSayControlClient.GetRtcMediaKeysAsync"/>.</summary>
        public static OneSayMediaKeyController FromControl(
            OneSayControlClient control,
            string connectionId,
            string roomId,
            long connectionGeneration,
            IOneSayMediaKeySink sink,
            Func<string?>? localIdentity = null,
            Action<OneSayException>? failed = null)
        {
            if (control is null)
            {
                throw new ArgumentNullException(nameof(control));
            }
            return new OneSayMediaKeyController(
                connectionId: connectionId,
                roomId: roomId,
                connectionGeneration: connectionGeneration,
                readKeys: async token =>
                {
                    OneSayResponse<RTCMediaKeysResource> response = await control.GetRtcMediaKeysAsync(
                        connectionId,
                        timeoutSeconds: 10.0,
                        cancellationToken: token).ConfigureAwait(false);
                    return response.Value;
                },
                sink: sink,
                localIdentity: localIdentity,
                failed: failed);
        }

        /// <summary>
        /// True only for a server-origin rotation notice: no sender participant (LiveKit server
        /// <c>RoomService.SendData</c>; a peer's data always carries one), reliable delivery, topic
        /// <see cref="RotationTopic"/>, and a payload of 1 to <see cref="MaxRotationNoticeBytes"/> bytes.
        /// </summary>
        public static bool IsServerRotationNotice(bool hasSenderParticipant, bool isReliable, string? topic, byte[]? payload)
        {
            return !hasSenderParticipant
                && isReliable
                && string.Equals(topic, RotationTopic, StringComparison.Ordinal)
                && payload is not null
                && payload.Length >= 1
                && payload.Length <= MaxRotationNoticeBytes;
        }

        /// <summary>The key index the local sender was last activated with, or null before the first sender key.</summary>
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

        public bool IsDisposed
        {
            get
            {
                lock (_gate)
                {
                    return _disposed;
                }
            }
        }

        /// <summary>
        /// Reads and installs the current keys; concurrent callers share one read. Throws the read's error or an
        /// <c>sdk.rtc_encryption</c> error for an invalid response, so a join fails closed.
        /// </summary>
        public async Task RefreshAsync()
        {
            bool progressed = await StartOrJoinFlight().ConfigureAwait(false);
            string? local = LocalIdentitySnapshot();
            CancellationTokenSource? cancelled = null;
            bool again = false;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _consecutiveFailures = 0;
                if (progressed)
                {
                    _noProgressRetries = 0;
                    _reported = false;
                    cancelled = TakeRetryDelayLocked();
                }
                if (HasPendingWorkLocked(local))
                {
                    ClearPendingWorkLocked();
                    again = true;
                }
            }
            CancelAndDispose(cancelled);
            if (again)
            {
                TriggerBackground(RefreshTrigger.Notice);
            }
        }

        /// <summary>Handles a server-origin rotation notice payload; anything invalid, stale or about this connection is ignored.</summary>
        public void OnRotationNotice(byte[] payload)
        {
            if (IsDisposed)
            {
                return;
            }
            RotationNotice? notice = ParseRotationNotice(payload, _roomId);
            if (notice is null)
            {
                return;
            }
            string? local = LocalIdentitySnapshot();
            CancellationTokenSource? cancelled;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                if (_observedResponse && !_hasLocalSender
                    && string.Equals(local, notice.PublisherIdentity, StringComparison.Ordinal))
                {
                    return;
                }
                if (_installedGenerations.TryGetValue(notice.PublisherIdentity, out long installed)
                    && installed >= notice.KeyGeneration)
                {
                    return;
                }
                _consecutiveFailures = 0;
                _noProgressRetries = 0;
                _reported = false;
                cancelled = TakeRetryDelayLocked();
            }
            CancelAndDispose(cancelled);
            TriggerBackground(RefreshTrigger.Notice, notice.PublisherIdentity, notice.KeyGeneration);
        }

        /// <summary>Handles an upstream LiveKit encryption or decryption failure with a bounded self-healing read.</summary>
        public void OnEncryptionError(string? participantIdentity = null)
        {
            ScheduleSelfHeal();
        }

        /// <summary>Handles a subscribed track; a publisher without installed keys starts a bounded self-healing read.</summary>
        public void OnTrackSubscribed(string publisherIdentity)
        {
            if (!IsNativeIdentity(publisherIdentity))
            {
                return;
            }
            lock (_gate)
            {
                if (_disposed || _knownPeers.Contains(publisherIdentity))
                {
                    return;
                }
            }
            ScheduleSelfHeal();
        }

        /// <summary>Handles a Room reconnect: resets the failure state and reads the keys once.</summary>
        public void OnReconnected()
        {
            CancellationTokenSource? cancelled;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _consecutiveFailures = 0;
                _noProgressRetries = 0;
                _reported = false;
                cancelled = TakeRetryDelayLocked();
            }
            CancelAndDispose(cancelled);
            TriggerBackground(RefreshTrigger.Reconnected);
        }

        /// <summary>
        /// Handles a local track published after the keys were installed: its new frame cryptor starts at key index 0,
        /// so the active sender key index is applied to it again.
        /// </summary>
        public void OnLocalTrackPublished()
        {
            _ = ReapplyActiveSenderKeyIndexAsync();
        }

        /// <summary>Stops all key work: pending work and any backoff are cancelled and the installed-key records are cleared.</summary>
        public void Dispose()
        {
            CancellationTokenSource? retry;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                ClearPendingWorkLocked();
                retry = TakeRetryDelayLocked();
                _installedGenerations.Clear();
                _installedLegacyEpochs.Clear();
                _knownPeers.Clear();
                _activeSenderKeyIndex = null;
                _activeSenderIdentity = null;
            }
            CancelAndDispose(retry);
            try
            {
                _lifetime.Cancel();
            }
            catch (AggregateException)
            {
            }
        }

        private enum RefreshTrigger
        {
            Notice,
            Reconnected,
            SelfHeal,
            Retry,
        }

        private OneSayException Unavailable(string message)
        {
            return new OneSayException(
                code: OneSayErrorCode.ResourceStateInvalid,
                errorMessage: message,
                errorType: "sdk.rtc_encryption",
                retryable: false);
        }

        private OneSayException InvalidResponse()
        {
            return Unavailable("RTC media key response is invalid.");
        }

        private Task<bool> StartOrJoinFlight()
        {
            TaskCompletionSource<bool> flight;
            lock (_gate)
            {
                if (_disposed)
                {
                    return Task.FromException<bool>(Unavailable("RTC media keys are closed."));
                }
                if (_inflight is not null)
                {
                    return _inflight;
                }
                flight = StartFlightLocked();
            }
            _ = ExecuteFlightAsync(flight);
            return flight.Task;
        }

        private TaskCompletionSource<bool> StartFlightLocked()
        {
            var flight = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _inflight = flight.Task;
            return flight;
        }

        private async Task ExecuteFlightAsync(TaskCompletionSource<bool> flight)
        {
            bool progressed = false;
            Exception? failure = null;
            try
            {
                progressed = await RefreshOnceAsync(_lifetimeToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (IsDisposed)
            {
                progressed = false;
            }
            catch (Exception error)
            {
                failure = error;
            }
            lock (_gate)
            {
                if (ReferenceEquals(_inflight, flight.Task))
                {
                    _inflight = null;
                }
            }
            if (failure is null)
            {
                flight.TrySetResult(progressed);
            }
            else
            {
                flight.TrySetException(failure);
            }
        }

        private async Task<bool> RefreshOnceAsync(CancellationToken cancellationToken)
        {
            RTCMediaKeysResource? value = await _readKeys(cancellationToken).ConfigureAwait(false);
            if (IsDisposed)
            {
                return false;
            }
            if (value is null
                || !string.Equals(value.ConnectionId, _connectionId, StringComparison.Ordinal)
                || value.ConnectionGeneration != _connectionGeneration
                || !string.Equals(value.MediaEncryption, "e2ee", StringComparison.Ordinal)
                || !TryParseRfc3339Milliseconds(value.IssuedAt, out long issuedAt)
                || value.Receivers is null
                || value.Receivers.Count > MaxReceivers)
            {
                throw InvalidResponse();
            }

            bool generationMode = string.Equals(value.KeyModel, GenerationKeyModel, StringComparison.Ordinal);
            if (!generationMode && value.KeyModel is not null)
            {
                throw InvalidResponse();
            }

            var allPlanned = new List<PlannedKey>();
            var receivers = new List<PlannedKey>();
            var sender = new List<PlannedKey>();
            try
            {
                var seenReceivers = new HashSet<string>(StringComparer.Ordinal);
                if (generationMode)
                {
                    foreach (RTCMediaKeyReceiver? receiver in value.Receivers)
                    {
                        if (receiver is null)
                        {
                            throw InvalidResponse();
                        }
                        if (!seenReceivers.Add(receiver.PublisherIdentity))
                        {
                            throw Unavailable("RTC media key response contains duplicate receiver identities.");
                        }
                        PlannedKey planned = PlanGeneration(receiver.PublisherIdentity, receiver.CurrentKey);
                        allPlanned.Add(planned);
                        receivers.Add(planned);
                    }
                    if (value.Sender is not null)
                    {
                        if (seenReceivers.Contains(value.Sender.PublisherIdentity))
                        {
                            throw Unavailable("RTC media key response sender collides with receiver.");
                        }
                        PlannedKey planned = PlanGeneration(value.Sender.PublisherIdentity, value.Sender.CurrentKey);
                        allPlanned.Add(planned);
                        sender.Add(planned);
                    }
                }
                else
                {
                    if (!TryParseRfc3339Milliseconds(value.ExpiresAt, out long legacyEnd)
                        || legacyEnd <= issuedAt
                        || legacyEnd - issuedAt > 2 * LegacyEpochMilliseconds)
                    {
                        throw InvalidResponse();
                    }
                    foreach (RTCMediaKeyReceiver? receiver in value.Receivers)
                    {
                        if (receiver is null)
                        {
                            throw InvalidResponse();
                        }
                        if (!seenReceivers.Add(receiver.PublisherIdentity))
                        {
                            throw Unavailable("RTC media key response contains duplicate receiver identities.");
                        }
                        List<PlannedKey> planned = PlanLegacy(receiver.PublisherIdentity, receiver.Keys, issuedAt, legacyEnd);
                        allPlanned.AddRange(planned);
                        receivers.AddRange(planned);
                    }
                    if (value.Sender is not null)
                    {
                        if (seenReceivers.Contains(value.Sender.PublisherIdentity))
                        {
                            throw Unavailable("RTC media key response sender collides with receiver.");
                        }
                        List<PlannedKey> planned = PlanLegacy(value.Sender.PublisherIdentity, value.Sender.Keys, issuedAt, legacyEnd);
                        allPlanned.AddRange(planned);
                        // The current epoch (first entry) is installed last, so it is the one activated.
                        planned.Reverse();
                        sender.AddRange(planned);
                    }
                }
            }
            catch
            {
                foreach (PlannedKey key in allPlanned)
                {
                    key.Clear();
                }
                throw;
            }

            bool progressed = false;
            int installedReceivers = 0;
            try
            {
                // Every receiver first.
                foreach (PlannedKey key in receivers)
                {
                    if (IsDisposed)
                    {
                        key.Clear();
                        continue;
                    }
                    if (IsInstalled(key))
                    {
                        key.Clear();
                        lock (_gate)
                        {
                            if (!_disposed)
                            {
                                _knownPeers.Add(key.Identity);
                            }
                        }
                        continue;
                    }
                    await InstallKeyAsync(key, cancellationToken).ConfigureAwait(false);
                    RecordInstalled(key, isReceiver: true);
                    installedReceivers++;
                    progressed = true;
                }

                lock (_gate)
                {
                    _observedResponse = true;
                    _hasLocalSender = sender.Count > 0;
                }

                // The local sender last; it is installed again whenever a receiver was installed in this read.
                bool installedAny = installedReceivers > 0;
                var installedSender = new List<PlannedKey>(sender.Count);
                foreach (PlannedKey key in sender)
                {
                    if (IsDisposed)
                    {
                        key.Clear();
                        continue;
                    }
                    bool fresh = !IsInstalled(key);
                    if (!fresh && !installedAny)
                    {
                        key.Clear();
                        continue;
                    }
                    await InstallKeyAsync(key, cancellationToken).ConfigureAwait(false);
                    installedAny = true;
                    installedSender.Add(key);
                    if (fresh)
                    {
                        progressed = true;
                    }
                }

                // Native LiveKit keeps the sender's active key index apart from the key provider, so the last
                // installed sender key is activated once. The sender's keys count as installed only after
                // activation returns, so a refresh after a failed activation installs and activates again.
                if (installedSender.Count > 0 && !IsDisposed)
                {
                    PlannedKey lastSenderKey = installedSender[installedSender.Count - 1];
                    await ActivateSenderAsync(lastSenderKey, cancellationToken).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (!_disposed)
                        {
                            foreach (PlannedKey key in installedSender)
                            {
                                RecordInstalled(key, isReceiver: false);
                            }
                            _activeSenderKeyIndex = lastSenderKey.KeyIndex;
                            _activeSenderIdentity = lastSenderKey.Identity;
                            _activationVersion++;
                        }
                    }
                }
                return progressed;
            }
            finally
            {
                foreach (PlannedKey key in allPlanned)
                {
                    key.Clear();
                }
            }
        }

        private async Task InstallKeyAsync(PlannedKey key, CancellationToken cancellationToken)
        {
            try
            {
                await _sink.InstallMediaKeyAsync(key.Material, key.Identity, key.KeyIndex, cancellationToken).ConfigureAwait(false);
            }
            catch (OneSayException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Unavailable("RTC media key could not be installed.");
            }
        }

        private async Task ActivateSenderAsync(PlannedKey key, CancellationToken cancellationToken)
        {
            try
            {
                await _sink.ActivateSenderKeyIndexAsync(key.KeyIndex, key.Identity, cancellationToken).ConfigureAwait(false);
            }
            catch (OneSayException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                throw Unavailable("RTC media key index could not be activated.");
            }
        }

        private PlannedKey PlanGeneration(string? identity, RTCMediaKeyGeneration? currentKey)
        {
            if (identity is null || !IsNativeIdentity(identity) || currentKey is null)
            {
                throw InvalidResponse();
            }
            long keyGeneration = currentKey.KeyGeneration;
            int keyIndex = currentKey.KeyIndex;
            if (keyGeneration < 0 || keyGeneration > MaxSafeInteger || keyIndex != (int)(keyGeneration % KeyRingSize))
            {
                throw InvalidResponse();
            }
            byte[]? material = DecodeKey(currentKey.Key);
            if (material is null)
            {
                throw InvalidResponse();
            }
            return new PlannedKey(generationModel: true, identity, keyGeneration, keyIndex, material);
        }

        private List<PlannedKey> PlanLegacy(string? identity, IReadOnlyList<RTCMediaKeyEntry>? keys, long issuedAt, long legacyEnd)
        {
            if (identity is null || !IsNativeIdentity(identity) || keys is null || keys.Count < 1 || keys.Count > 2)
            {
                throw InvalidResponse();
            }
            long current = FloorDivide(issuedAt, LegacyEpochMilliseconds);
            var planned = new List<PlannedKey>(keys.Count);
            for (int position = 0; position < keys.Count; position++)
            {
                RTCMediaKeyEntry? entry = keys[position];
                byte[]? material = entry is null ? null : DecodeKey(entry.Key);
                bool valid = entry is not null
                    && material is not null
                    && entry.Epoch == current + position
                    && entry.KeyIndex == (int)(entry.Epoch % KeyRingSize)
                    && TryParseRfc3339Milliseconds(entry.StartsAt, out long startsAt)
                    && TryParseRfc3339Milliseconds(entry.EndsAt, out long endsAt)
                    && startsAt == entry.Epoch * LegacyEpochMilliseconds
                    && endsAt == startsAt + LegacyEpochMilliseconds
                    && startsAt < legacyEnd;
                if (!valid)
                {
                    if (material is not null)
                    {
                        CryptographicOperations.ZeroMemory(material);
                    }
                    foreach (PlannedKey previous in planned)
                    {
                        previous.Clear();
                    }
                    throw InvalidResponse();
                }
                planned.Add(new PlannedKey(generationModel: false, identity, entry!.Epoch, entry.KeyIndex, material!));
            }
            return planned;
        }

        private bool IsInstalled(PlannedKey key)
        {
            lock (_gate)
            {
                if (key.GenerationModel)
                {
                    return _installedGenerations.TryGetValue(key.Identity, out long current) && current >= key.Sequence;
                }
                return _installedLegacyEpochs.TryGetValue(key.Identity, out SortedSet<long>? epochs) && epochs.Contains(key.Sequence);
            }
        }

        private void RecordInstalled(PlannedKey key, bool isReceiver)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                if (key.GenerationModel)
                {
                    if (!_installedGenerations.TryGetValue(key.Identity, out long previous) || key.Sequence > previous)
                    {
                        _installedGenerations[key.Identity] = key.Sequence;
                    }
                }
                else
                {
                    if (!_installedLegacyEpochs.TryGetValue(key.Identity, out SortedSet<long>? epochs))
                    {
                        epochs = new SortedSet<long>();
                        _installedLegacyEpochs[key.Identity] = epochs;
                    }
                    epochs.Add(key.Sequence);
                    // Bounded bookkeeping: at most one ring of epochs per identity.
                    while (epochs.Count > KeyRingSize)
                    {
                        epochs.Remove(epochs.Min);
                    }
                }
                if (isReceiver)
                {
                    _knownPeers.Add(key.Identity);
                }
            }
        }

        private void TriggerBackground(RefreshTrigger trigger, string? targetIdentity = null, long targetGeneration = 0)
        {
            TaskCompletionSource<bool> flight;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                if (_inflight is not null)
                {
                    if (targetIdentity is not null)
                    {
                        if (!_pendingNoticeTargets.TryGetValue(targetIdentity, out long previous) || targetGeneration > previous)
                        {
                            _pendingNoticeTargets[targetIdentity] = targetGeneration;
                        }
                    }
                    else
                    {
                        _pendingGeneralRefresh = true;
                    }
                    return;
                }
                flight = StartFlightLocked();
            }
            _ = ExecuteFlightAsync(flight);
            _ = ContinueBackgroundAsync(flight.Task, trigger);
        }

        private async Task ContinueBackgroundAsync(Task<bool> flight, RefreshTrigger trigger)
        {
            bool progressed;
            try
            {
                progressed = await flight.ConfigureAwait(false);
            }
            catch (Exception error)
            {
                HandleBackgroundFailure(error);
                return;
            }
            HandleBackgroundSuccess(progressed, trigger);
        }

        private void HandleBackgroundSuccess(bool progressed, RefreshTrigger trigger)
        {
            string? local = LocalIdentitySnapshot();
            CancellationTokenSource? cancelled = null;
            bool again = false;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _consecutiveFailures = 0;
                if (progressed)
                {
                    _noProgressRetries = 0;
                    _reported = false;
                    cancelled = TakeRetryDelayLocked();
                }
                else if (trigger == RefreshTrigger.SelfHeal)
                {
                    _noProgressRetries++;
                }
                if (HasPendingWorkLocked(local))
                {
                    ClearPendingWorkLocked();
                    again = progressed || _noProgressRetries < MaxRetries;
                }
            }
            CancelAndDispose(cancelled);
            if (again)
            {
                TriggerBackground(RefreshTrigger.Notice);
            }
        }

        private void HandleBackgroundFailure(Exception error)
        {
            bool nonRetryable = error is OneSayException known && !known.Retryable;
            int failures = 0;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                ClearPendingWorkLocked();
                if (!nonRetryable)
                {
                    _consecutiveFailures++;
                    failures = _consecutiveFailures;
                }
            }
            if (nonRetryable)
            {
                ReportFailure(error);
                return;
            }
            if (failures <= MaxRetries)
            {
                ScheduleBackoff(RefreshTrigger.Retry, failures - 1);
            }
            else
            {
                ReportFailure(error);
            }
        }

        private void ScheduleBackoff(RefreshTrigger trigger, int attempt)
        {
            CancellationTokenSource delaySource;
            CancellationToken token;
            lock (_gate)
            {
                if (_disposed || _retryDelay is not null)
                {
                    return;
                }
                delaySource = new CancellationTokenSource();
                token = delaySource.Token;
                _retryDelay = delaySource;
            }
            TimeSpan wait = BackoffDelays[Math.Min(Math.Max(0, attempt), BackoffDelays.Count - 1)];
            _ = RunRetryDelayAsync(delaySource, token, wait, trigger);
        }

        private async Task RunRetryDelayAsync(CancellationTokenSource delaySource, CancellationToken token, TimeSpan wait, RefreshTrigger trigger)
        {
            bool completed;
            try
            {
                await _delayAsync(wait, token).ConfigureAwait(false);
                completed = true;
            }
            catch (Exception)
            {
                completed = false;
            }
            bool owned;
            bool fire;
            lock (_gate)
            {
                owned = ReferenceEquals(_retryDelay, delaySource);
                if (owned)
                {
                    _retryDelay = null;
                }
                fire = owned && completed && !_disposed && !token.IsCancellationRequested;
            }
            if (owned)
            {
                delaySource.Dispose();
            }
            if (fire)
            {
                TriggerBackground(trigger);
            }
        }

        private void ScheduleSelfHeal()
        {
            bool now;
            int attempt;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                if (_inflight is not null)
                {
                    if (_noProgressRetries < MaxRetries && _consecutiveFailures < MaxRetries)
                    {
                        _pendingGeneralRefresh = true;
                    }
                    return;
                }
                if (_retryDelay is not null)
                {
                    return;
                }
                if (_noProgressRetries >= MaxRetries || _consecutiveFailures >= MaxRetries)
                {
                    return;
                }
                now = _noProgressRetries == 0 && _consecutiveFailures == 0;
                attempt = Math.Max(_noProgressRetries, _consecutiveFailures) - 1;
            }
            if (now)
            {
                TriggerBackground(RefreshTrigger.SelfHeal);
            }
            else
            {
                ScheduleBackoff(RefreshTrigger.SelfHeal, attempt);
            }
        }

        private async Task ReapplyActiveSenderKeyIndexAsync()
        {
            // Re-applied while a concurrent read activates a newer index, so the newest index always lands last.
            for (int pass = 0; pass <= MaxRetries; pass++)
            {
                int keyIndex;
                string identity;
                long version;
                lock (_gate)
                {
                    if (_disposed || _activeSenderKeyIndex is null || _activeSenderIdentity is null)
                    {
                        return;
                    }
                    keyIndex = _activeSenderKeyIndex.Value;
                    identity = _activeSenderIdentity;
                    version = _activationVersion;
                }
                try
                {
                    await _sink.ActivateSenderKeyIndexAsync(keyIndex, identity, _lifetimeToken).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    if (!IsDisposed && !(error is OperationCanceledException))
                    {
                        ReportFailure(error);
                    }
                    return;
                }
                lock (_gate)
                {
                    if (_disposed || _activationVersion == version)
                    {
                        return;
                    }
                }
            }
        }

        private void ReportFailure(Exception error)
        {
            lock (_gate)
            {
                if (_reported || _disposed)
                {
                    return;
                }
                _reported = true;
            }
            OneSayException reported = error as OneSayException ?? Unavailable("RTC media keys could not be refreshed.");
            try
            {
                _failed?.Invoke(reported);
            }
            catch (Exception)
            {
                // A throwing callback never stops key handling.
            }
        }

        private bool HasPendingWorkLocked(string? local)
        {
            string? localId = _observedResponse && !_hasLocalSender ? local : null;
            if (_pendingNoticeTargets.Count > 0)
            {
                List<string>? satisfied = null;
                foreach (KeyValuePair<string, long> target in _pendingNoticeTargets)
                {
                    bool self = !string.IsNullOrEmpty(localId) && string.Equals(target.Key, localId, StringComparison.Ordinal);
                    bool installed = _installedGenerations.TryGetValue(target.Key, out long generation) && generation >= target.Value;
                    if (self || installed)
                    {
                        (satisfied ??= new List<string>()).Add(target.Key);
                    }
                }
                if (satisfied is not null)
                {
                    foreach (string identity in satisfied)
                    {
                        _pendingNoticeTargets.Remove(identity);
                    }
                }
            }
            return _pendingGeneralRefresh || _pendingNoticeTargets.Count > 0;
        }

        private void ClearPendingWorkLocked()
        {
            _pendingGeneralRefresh = false;
            _pendingNoticeTargets.Clear();
        }

        private CancellationTokenSource? TakeRetryDelayLocked()
        {
            CancellationTokenSource? pending = _retryDelay;
            _retryDelay = null;
            return pending;
        }

        private string? LocalIdentitySnapshot()
        {
            if (_localIdentity is null)
            {
                return null;
            }
            try
            {
                return _localIdentity();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void CancelAndDispose(CancellationTokenSource? source)
        {
            if (source is null)
            {
                return;
            }
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException)
            {
            }
            source.Dispose();
        }

        private static bool IsNativeIdentity(string? identity)
        {
            if (identity is null || identity.Length != IdentityLength)
            {
                return false;
            }
            for (int i = 0; i < identity.Length; i++)
            {
                char c = identity[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    return false;
                }
            }
            return true;
        }

        private static byte[]? DecodeKey(string? encoded)
        {
            if (encoded is null || encoded.Length != 44)
            {
                return null;
            }
            byte[] decoded;
            try
            {
                decoded = Convert.FromBase64String(encoded);
            }
            catch (FormatException)
            {
                return null;
            }
            if (decoded.Length != MediaKeyByteLength)
            {
                CryptographicOperations.ZeroMemory(decoded);
                return null;
            }
            return decoded;
        }

        private static long FloorDivide(long value, long divisor)
        {
            long quotient = value / divisor;
            return (value % divisor != 0 && value < 0) ? quotient - 1 : quotient;
        }

        /// <summary>Parses an RFC 3339 date-time (offset required, any number of fraction digits) to Unix milliseconds. Parse only; never compared with a local clock.</summary>
        private static bool TryParseRfc3339Milliseconds(string? text, out long unixMilliseconds)
        {
            unixMilliseconds = 0;
            if (text is null || text.Length < 20)
            {
                return false;
            }
            if (!TryDigits(text, 0, 4, out int year) || text[4] != '-'
                || !TryDigits(text, 5, 2, out int month) || text[7] != '-'
                || !TryDigits(text, 8, 2, out int day)
                || (text[10] != 'T' && text[10] != 't')
                || !TryDigits(text, 11, 2, out int hour) || text[13] != ':'
                || !TryDigits(text, 14, 2, out int minute) || text[16] != ':'
                || !TryDigits(text, 17, 2, out int second))
            {
                return false;
            }
            int position = 19;
            long fraction = 0;
            if (text[position] == '.')
            {
                position++;
                int digits = 0;
                while (position < text.Length && text[position] >= '0' && text[position] <= '9')
                {
                    if (digits < 3)
                    {
                        fraction = (fraction * 10) + (text[position] - '0');
                    }
                    digits++;
                    position++;
                }
                if (digits == 0)
                {
                    return false;
                }
                for (int pad = digits; pad < 3; pad++)
                {
                    fraction *= 10;
                }
            }
            if (position >= text.Length)
            {
                return false;
            }
            int offsetMinutes;
            char zone = text[position];
            if ((zone == 'Z' || zone == 'z') && position + 1 == text.Length)
            {
                offsetMinutes = 0;
            }
            else if ((zone == '+' || zone == '-') && position + 6 == text.Length
                && TryDigits(text, position + 1, 2, out int offsetHours) && text[position + 3] == ':'
                && TryDigits(text, position + 4, 2, out int offsetMinute)
                && offsetHours <= 23 && offsetMinute <= 59)
            {
                offsetMinutes = (zone == '-' ? -1 : 1) * ((offsetHours * 60) + offsetMinute);
            }
            else
            {
                return false;
            }
            if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
                || hour > 23 || minute > 59 || second > 59)
            {
                return false;
            }
            long wholeSeconds = new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero).ToUnixTimeMilliseconds();
            unixMilliseconds = wholeSeconds + fraction - (offsetMinutes * 60000L);
            return true;
        }

        private static bool TryDigits(string text, int start, int count, out int value)
        {
            value = 0;
            if (start + count > text.Length)
            {
                return false;
            }
            for (int i = start; i < start + count; i++)
            {
                char c = text[i];
                if (c < '0' || c > '9')
                {
                    return false;
                }
                value = (value * 10) + (c - '0');
            }
            return true;
        }

        private static RotationNotice? ParseRotationNotice(byte[]? payload, string expectedRoomId)
        {
            if (payload is null || payload.Length == 0 || payload.Length > MaxRotationNoticeBytes)
            {
                return null;
            }
            try
            {
                var reader = new Utf8JsonReader(payload, new JsonReaderOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 3,
                });
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    return null;
                }
                var seen = new HashSet<string>(StringComparer.Ordinal);
                bool versionValid = false;
                string? roomId = null;
                string? publisherIdentity = null;
                string? reason = null;
                long keyGeneration = -1;
                bool closed = false;
                for (int property = 0; property <= 5; property++)
                {
                    if (!reader.Read())
                    {
                        return null;
                    }
                    if (reader.TokenType == JsonTokenType.EndObject)
                    {
                        closed = true;
                        break;
                    }
                    if (reader.TokenType != JsonTokenType.PropertyName)
                    {
                        return null;
                    }
                    string name = reader.GetString() ?? string.Empty;
                    if (!seen.Add(name) || !reader.Read())
                    {
                        return null;
                    }
                    switch (name)
                    {
                        case "v":
                            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out long version) || version != 1)
                            {
                                return null;
                            }
                            versionValid = true;
                            break;
                        case "room_id":
                            if (reader.TokenType != JsonTokenType.String)
                            {
                                return null;
                            }
                            roomId = reader.GetString();
                            break;
                        case "publisher_identity":
                            if (reader.TokenType != JsonTokenType.String)
                            {
                                return null;
                            }
                            publisherIdentity = reader.GetString();
                            break;
                        case "key_generation":
                            if (reader.TokenType != JsonTokenType.Number
                                || !reader.TryGetInt64(out long generation)
                                || generation < 0
                                || generation > MaxSafeInteger)
                            {
                                return null;
                            }
                            keyGeneration = generation;
                            break;
                        case "reason":
                            if (reader.TokenType != JsonTokenType.String)
                            {
                                return null;
                            }
                            reason = reader.GetString();
                            break;
                        default:
                            return null;
                    }
                }
                if (!closed || reader.Read())
                {
                    return null;
                }
                if (seen.Count != 5
                    || !versionValid
                    || !string.Equals(roomId, expectedRoomId, StringComparison.Ordinal)
                    || publisherIdentity is null
                    || !IsNativeIdentity(publisherIdentity)
                    || keyGeneration < 0
                    || reason is null
                    || !NoticeReasons.Contains(reason))
                {
                    return null;
                }
                return new RotationNotice(publisherIdentity, keyGeneration);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private sealed class RotationNotice
        {
            public RotationNotice(string publisherIdentity, long keyGeneration)
            {
                PublisherIdentity = publisherIdentity;
                KeyGeneration = keyGeneration;
            }

            public string PublisherIdentity { get; }
            public long KeyGeneration { get; }
        }

        private sealed class PlannedKey
        {
            public PlannedKey(bool generationModel, string identity, long sequence, int keyIndex, byte[] material)
            {
                GenerationModel = generationModel;
                Identity = identity;
                Sequence = sequence;
                KeyIndex = keyIndex;
                Material = material;
            }

            /// <summary>True for a key generation, false for a legacy epoch.</summary>
            public bool GenerationModel { get; }
            public string Identity { get; }
            /// <summary>The key generation or the legacy epoch.</summary>
            public long Sequence { get; }
            public int KeyIndex { get; }
            public byte[] Material { get; }

            public void Clear()
            {
                CryptographicOperations.ZeroMemory(Material);
            }
        }
    }
}
