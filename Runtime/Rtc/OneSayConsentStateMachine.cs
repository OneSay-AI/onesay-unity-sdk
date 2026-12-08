#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Rtc
{
    /// <summary>Canonical LiveKit participant attribute keys for OneSay visitor conversation content consent.</summary>
    public static class OneSayConsentAttributes
    {
        public const string ContentDelivery = "onesay.consent.content_delivery";
        public const string Epoch = "onesay.consent.epoch";
    }

    /// <summary>Immutable (state, epoch) snapshot for visitor conversation content delivery consent.</summary>
    public sealed class OneSayVisitorConsentSnapshot : IEquatable<OneSayVisitorConsentSnapshot>
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public OneSayVisitorConsentSnapshot(VisitorContentConsentState state, long epoch)
        {
            if (epoch < 1)
            {
                throw OneSayException.InvalidInput("Visitor consent epoch must be >= 1.");
            }
            State = state;
            Epoch = epoch;
        }

        public VisitorContentConsentState State { get; }
        public long Epoch { get; }

        public bool Equals(OneSayVisitorConsentSnapshot? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(this, other)) return true;
            return State == other.State && Epoch == other.Epoch;
        }

        public override bool Equals(object? obj) => Equals(obj as OneSayVisitorConsentSnapshot);

        public override int GetHashCode()
        {
            unchecked
            {
                return (((int)State) * 397) ^ Epoch.GetHashCode();
            }
        }

        public static OneSayVisitorConsentSnapshot? Parse(VisitorContentConsentState? state, long? epoch)
        {
            if (!state.HasValue || !epoch.HasValue || epoch.Value < 1)
            {
                return null;
            }
            return new OneSayVisitorConsentSnapshot(state.Value, epoch.Value);
        }

        public static OneSayVisitorConsentSnapshot? Parse(string? rawState, long? epoch)
        {
            if (string.IsNullOrEmpty(rawState) || !epoch.HasValue || epoch.Value < 1)
            {
                return null;
            }
            if (!TryParseConsentState(rawState, out VisitorContentConsentState parsedState))
            {
                return null;
            }
            return new OneSayVisitorConsentSnapshot(parsedState, epoch.Value);
        }

        public static OneSayVisitorConsentSnapshot? ParseAttributes(IReadOnlyDictionary<string, string>? attributes)
        {
            if (attributes is null)
            {
                return null;
            }
            if (!attributes.TryGetValue(OneSayConsentAttributes.ContentDelivery, out string? rawState)
                || !attributes.TryGetValue(OneSayConsentAttributes.Epoch, out string? rawEpoch))
            {
                return null;
            }
            long? epoch = ParsePositiveEpoch(rawEpoch);
            if (!epoch.HasValue)
            {
                return null;
            }
            return Parse(rawState, epoch.Value);
        }

        /// <summary>
        /// Reads consent attributes from a participant JWT "attributes" claim.
        /// Deliberately never inspects or compares any JWT expiry claim against local wall clock.
        /// </summary>
        public static OneSayVisitorConsentSnapshot? ParseFromJwtClaims(string? token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return null;
            }
            string[] segments = token.Split('.');
            if (segments.Length != 3 || string.IsNullOrEmpty(segments[1]))
            {
                return null;
            }
            byte[]? payloadBytes = TryDecodeBase64Url(segments[1]);
            if (payloadBytes is null)
            {
                return null;
            }
            try
            {
                string json = StrictUtf8.GetString(payloadBytes);
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        return null;
                    }
                    if (!doc.RootElement.TryGetProperty("attributes", out JsonElement attrsElement)
                        || attrsElement.ValueKind != JsonValueKind.Object)
                    {
                        return null;
                    }
                    var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (JsonProperty prop in attrsElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            string? val = prop.Value.GetString();
                            if (val is not null)
                            {
                                attrs[prop.Name] = val;
                            }
                        }
                    }
                    return ParseAttributes(attrs);
                }
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool TryParseConsentState(string raw, out VisitorContentConsentState state)
        {
            switch (raw)
            {
                case "granted":
                    state = VisitorContentConsentState.Granted;
                    return true;
                case "denied":
                    state = VisitorContentConsentState.Denied;
                    return true;
                case "withdrawn":
                    state = VisitorContentConsentState.Withdrawn;
                    return true;
                default:
                    state = VisitorContentConsentState.Denied;
                    return false;
            }
        }

        private static long? ParsePositiveEpoch(string? raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.Length > 19)
            {
                return null;
            }
            if (raw[0] < '1' || raw[0] > '9')
            {
                return null;
            }
            for (int i = 1; i < raw.Length; i++)
            {
                if (raw[i] < '0' || raw[i] > '9')
                {
                    return null;
                }
            }
            if (long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) && parsed >= 1)
            {
                return parsed;
            }
            return null;
        }

        private static byte[]? TryDecodeBase64Url(string segment)
        {
            string normalized = segment.Replace('-', '+').Replace('_', '/');
            int rem = normalized.Length % 4;
            if (rem == 2)
            {
                normalized += "==";
            }
            else if (rem == 3)
            {
                normalized += "=";
            }
            else if (rem == 1)
            {
                return null;
            }
            try
            {
                return Convert.FromBase64String(normalized);
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Pure, deterministic monotonic (state, epoch) consent reducer.
    /// Never regresses to a lower epoch and permits same-epoch transitions strictly toward Withdrawn.
    /// </summary>
    public sealed class OneSayConsentReducer
    {
        private OneSayVisitorConsentSnapshot? _current;

        public OneSayConsentReducer(OneSayVisitorConsentSnapshot? initial = null)
        {
            _current = initial is not null && initial.Epoch >= 1 ? initial : null;
        }

        public OneSayVisitorConsentSnapshot? Current => _current;
        public bool HasAuthoritativeState => _current is not null;
        public VisitorContentConsentState EffectiveState => _current?.State ?? VisitorContentConsentState.Denied;
        public long EffectiveEpoch => _current?.Epoch ?? 0;

        public bool Apply(OneSayVisitorConsentSnapshot incoming)
        {
            if (incoming is null || incoming.Epoch < 1)
            {
                return false;
            }
            OneSayVisitorConsentSnapshot? existing = _current;
            if (existing is null)
            {
                _current = incoming;
                return true;
            }
            if (incoming.Epoch > existing.Epoch)
            {
                _current = incoming;
                return true;
            }
            if (incoming.Epoch < existing.Epoch)
            {
                return false;
            }
            if (incoming.State == VisitorContentConsentState.Withdrawn
                && existing.State != VisitorContentConsentState.Withdrawn)
            {
                _current = incoming;
                return true;
            }
            return false;
        }

        public void Reset()
        {
            _current = null;
        }
    }

    /// <summary>Thread-safe monotonic visitor consent state machine with subscriber notifications.</summary>
    public sealed class OneSayConsentStateMachine
    {
        private readonly object _gate = new object();
        private readonly OneSayConsentReducer _reducer;
        private readonly Dictionary<int, Action<OneSayVisitorConsentSnapshot>> _listeners =
            new Dictionary<int, Action<OneSayVisitorConsentSnapshot>>();
        private int _nextListenerId = 1;

        public OneSayConsentStateMachine(OneSayVisitorConsentSnapshot? initial = null)
        {
            _reducer = new OneSayConsentReducer(initial);
        }

        public OneSayVisitorConsentSnapshot? CurrentSnapshot
        {
            get
            {
                lock (_gate)
                {
                    return _reducer.Current;
                }
            }
        }

        public VisitorContentConsentState EffectiveState
        {
            get
            {
                lock (_gate)
                {
                    return _reducer.EffectiveState;
                }
            }
        }

        public long EffectiveEpoch
        {
            get
            {
                lock (_gate)
                {
                    return _reducer.EffectiveEpoch;
                }
            }
        }

        public bool Apply(OneSayVisitorConsentSnapshot incoming)
        {
            List<Action<OneSayVisitorConsentSnapshot>>? toNotify = null;
            OneSayVisitorConsentSnapshot? latest = null;
            bool changed;
            lock (_gate)
            {
                changed = _reducer.Apply(incoming);
                if (changed && _reducer.Current is not null && _listeners.Count > 0)
                {
                    latest = _reducer.Current;
                    toNotify = new List<Action<OneSayVisitorConsentSnapshot>>(_listeners.Values);
                }
            }
            if (toNotify is not null && latest is not null)
            {
                for (int i = 0; i < toNotify.Count; i++)
                {
                    toNotify[i](latest);
                }
            }
            return changed;
        }

        public bool ApplyAttributes(IReadOnlyDictionary<string, string>? attributes)
        {
            OneSayVisitorConsentSnapshot? snapshot = OneSayVisitorConsentSnapshot.ParseAttributes(attributes);
            return snapshot is not null && Apply(snapshot);
        }

        public bool ApplyResource(VisitorContentConsentResource? resource)
        {
            if (resource is null)
            {
                return false;
            }
            OneSayVisitorConsentSnapshot? snapshot = OneSayVisitorConsentSnapshot.Parse(resource.State, resource.ConsentEpoch);
            return snapshot is not null && Apply(snapshot);
        }

        public bool ApplyJwt(string? token)
        {
            OneSayVisitorConsentSnapshot? snapshot = OneSayVisitorConsentSnapshot.ParseFromJwtClaims(token);
            return snapshot is not null && Apply(snapshot);
        }

        public IDisposable Subscribe(Action<OneSayVisitorConsentSnapshot> callback, bool emitCurrent = true)
        {
            if (callback is null)
            {
                throw new ArgumentNullException(nameof(callback));
            }
            int listenerId;
            OneSayVisitorConsentSnapshot? current = null;
            lock (_gate)
            {
                listenerId = _nextListenerId++;
                _listeners[listenerId] = callback;
                if (emitCurrent)
                {
                    current = _reducer.Current;
                }
            }
            if (current is not null)
            {
                callback(current);
            }
            return new SubscriptionHandle(this, listenerId);
        }

        public void Reset()
        {
            lock (_gate)
            {
                _reducer.Reset();
            }
        }

        private void Unsubscribe(int listenerId)
        {
            lock (_gate)
            {
                _listeners.Remove(listenerId);
            }
        }

        private sealed class SubscriptionHandle : IDisposable
        {
            private readonly OneSayConsentStateMachine _owner;
            private readonly int _id;
            private int _disposed;

            public SubscriptionHandle(OneSayConsentStateMachine owner, int id)
            {
                _owner = owner;
                _id = id;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _owner.Unsubscribe(_id);
                }
            }
        }
    }

    /// <summary>Minimal participant surface inspected by <see cref="OneSayConsentBridge"/>.</summary>
    public interface IOneSayConsentParticipant
    {
        string? Identity { get; }
        IReadOnlyDictionary<string, string>? Attributes { get; }
    }

    /// <summary>Non-intrusive event surface adapting a LiveKit Room for <see cref="OneSayConsentBridge"/>.</summary>
    public interface IOneSayConsentRoomAdapter
    {
        IOneSayConsentParticipant? LocalParticipant { get; }
        event Action<IOneSayConsentParticipant, IReadOnlyDictionary<string, string>>? ParticipantAttributesChanged;
        event Action? Connected;
        event Action? Reconnected;
        event Action? Reconnecting;
    }

    /// <summary>
    /// Non-intrusive consent observer attached to a LiveKit room adapter.
    /// Synchronizes on Connected and Reconnected, merges full participant attributes with changed diffs,
    /// rejects empty identity matches, and performs ZERO teardown or side effects during Reconnecting.
    /// </summary>
    public sealed class OneSayConsentBridge : IDisposable
    {
        private readonly IOneSayConsentRoomAdapter _room;
        private readonly OneSayTokenSource? _tokenSource;
        private readonly Action? _extraCleanup;
        private int _detached;

        public OneSayConsentBridge(
            IOneSayConsentRoomAdapter room,
            OneSayConsentStateMachine? stateMachine = null,
            OneSayTokenSource? tokenSource = null,
            Action? extraCleanup = null)
        {
            _room = room ?? throw new ArgumentNullException(nameof(room));
            StateMachine = stateMachine ?? new OneSayConsentStateMachine();
            _tokenSource = tokenSource;
            _extraCleanup = extraCleanup;

            _room.ParticipantAttributesChanged += OnParticipantAttributesChanged;
            _room.Connected += SyncFromRoomAndAdmission;
            _room.Reconnected += SyncFromRoomAndAdmission;
            // Deliberately do NOT register any teardown, unsubscription, or disconnect on _room.Reconnecting.

            SyncFromRoomAndAdmission();
        }

        public OneSayConsentStateMachine StateMachine { get; }
        public bool IsDetached => Volatile.Read(ref _detached) != 0;

        public static bool IsLocalParticipant(
            IOneSayConsentParticipant? localParticipant,
            IOneSayConsentParticipant? participant)
        {
            if (localParticipant is null || participant is null)
            {
                return false;
            }
            if (ReferenceEquals(localParticipant, participant))
            {
                return true;
            }
            string? localId = localParticipant.Identity;
            string? participantId = participant.Identity;
            if (string.IsNullOrEmpty(localId) || string.IsNullOrEmpty(participantId))
            {
                return false;
            }
            return string.Equals(localId, participantId, StringComparison.Ordinal);
        }

        public async Task<VisitorContentConsentResource> GrantVisitorConsentAsync(
            string? noticeVersion = null,
            string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            if (_tokenSource is null)
            {
                throw OneSayException.InvalidInput(
                    "GrantVisitorConsentAsync requires a guest OneSayTokenSource passed to OneSayConsentBridge.");
            }
            VisitorContentConsentResource resource = await _tokenSource.GrantVisitorContentConsentAsync(
                noticeVersion,
                idempotencyKey,
                cancellationToken).ConfigureAwait(false);
            StateMachine.ApplyResource(resource);
            return resource;
        }

        public async Task<VisitorContentConsentResource> WithdrawVisitorConsentAsync(
            string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            if (_tokenSource is null)
            {
                throw OneSayException.InvalidInput(
                    "WithdrawVisitorConsentAsync requires a guest OneSayTokenSource passed to OneSayConsentBridge.");
            }
            VisitorContentConsentResource resource = await _tokenSource.WithdrawVisitorContentConsentAsync(
                idempotencyKey,
                cancellationToken).ConfigureAwait(false);
            StateMachine.ApplyResource(resource);
            return resource;
        }

        public void Detach()
        {
            if (Interlocked.Exchange(ref _detached, 1) != 0)
            {
                return;
            }
            _room.ParticipantAttributesChanged -= OnParticipantAttributesChanged;
            _room.Connected -= SyncFromRoomAndAdmission;
            _room.Reconnected -= SyncFromRoomAndAdmission;
            _extraCleanup?.Invoke();
        }

        public void Dispose()
        {
            Detach();
        }

        private void SyncFromRoomAndAdmission()
        {
            if (IsDetached)
            {
                return;
            }
            if (_tokenSource is not null)
            {
                OneSayAdmissionSnapshot? admission = _tokenSource.LastAdmission;
                if (admission?.Consent is not null)
                {
                    StateMachine.Apply(admission.Consent);
                }
            }
            IOneSayConsentParticipant? local = _room.LocalParticipant;
            if (local?.Attributes is not null)
            {
                StateMachine.ApplyAttributes(local.Attributes);
            }
        }

        private void OnParticipantAttributesChanged(
            IOneSayConsentParticipant participant,
            IReadOnlyDictionary<string, string> changedAttributes)
        {
            if (IsDetached)
            {
                return;
            }
            if (!IsLocalParticipant(_room.LocalParticipant, participant))
            {
                return;
            }
            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            if (participant.Attributes is not null)
            {
                foreach (KeyValuePair<string, string> kvp in participant.Attributes)
                {
                    if (kvp.Key is not null && kvp.Value is not null)
                    {
                        merged[kvp.Key] = kvp.Value;
                    }
                }
            }
            if (changedAttributes is not null)
            {
                foreach (KeyValuePair<string, string> kvp in changedAttributes)
                {
                    if (kvp.Key is not null && kvp.Value is not null)
                    {
                        merged[kvp.Key] = kvp.Value;
                    }
                }
            }
            StateMachine.ApplyAttributes(new ReadOnlyDictionary<string, string>(merged));
        }
    }
}
