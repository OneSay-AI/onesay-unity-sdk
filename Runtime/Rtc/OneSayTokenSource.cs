#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OneSay.Sdk.Control;
using OneSay.Sdk.Control.Generated;

namespace OneSay.Sdk.Rtc
{
    /// <summary>Supported pre-join admission modes for <see cref="OneSayTokenSource"/>.</summary>
    public enum OneSayTokenSourceMode
    {
        Guest,
        Authenticated,
        Device,
    }

    /// <summary>Non-secret metadata captured from the latest successful pre-join admission.</summary>
    public sealed class OneSayAdmissionSnapshot
    {
        public OneSayAdmissionSnapshot(
            string? roomId,
            string? connectionId,
            string? participantId,
            string? agentCallLinkId = null,
            long? connectionGeneration = null,
            OneSayVisitorConsentSnapshot? consent = null,
            RTCConnectionCapabilities? capabilities = null,
            string? microphonePublicationId = null)
        {
            RoomId = roomId;
            ConnectionId = connectionId;
            ParticipantId = participantId;
            AgentCallLinkId = agentCallLinkId;
            ConnectionGeneration = connectionGeneration;
            Consent = consent;
            Capabilities = capabilities;
            MicrophonePublicationId = microphonePublicationId;
        }

        public string? RoomId { get; }
        public string? ConnectionId { get; }
        public string? ParticipantId { get; }
        public string? AgentCallLinkId { get; }
        public long? ConnectionGeneration { get; }
        public OneSayVisitorConsentSnapshot? Consent { get; }
        public RTCConnectionCapabilities? Capabilities { get; }
        public string? MicrophonePublicationId { get; }
    }

    /// <summary>Pre-join connection material handed directly to stock LiveKit Room.Connect().</summary>
    public sealed class OneSayConnectionMaterial
    {
        public OneSayConnectionMaterial(
            string serverUrl,
            string participantToken,
            string? participantName = null,
            string? roomName = null,
            OneSayAdmissionSnapshot? admission = null)
        {
            ServerUrl = serverUrl ?? throw new ArgumentNullException(nameof(serverUrl));
            ParticipantToken = participantToken ?? throw new ArgumentNullException(nameof(participantToken));
            ParticipantName = participantName;
            RoomName = roomName;
            Admission = admission;
        }

        public string ServerUrl { get; }
        public string ParticipantToken { get; private set; }
        public string? ParticipantName { get; }
        public string? RoomName { get; }
        public OneSayAdmissionSnapshot? Admission { get; }

        /// <summary>Drops the in-memory participant token reference immediately after Room.Connect consumes it.</summary>
        public void ClearToken()
        {
            ParticipantToken = string.Empty;
        }
    }

    /// <summary>
    /// LiveKit-native pre-join RTC token source supporting Guest, Authenticated Room, and Device modes.
    /// Enforces zero local wall-clock JWT expiry validation, zero post-join Control mutations,
    /// zero call-expiry or lease-renewal timers, and immediate byte-buffer zeroization on ClearSecrets().
    /// </summary>
    public sealed class OneSayTokenSource : IDisposable
    {
        public const int MaxRoomPreparationAttempts = 20;
        public const int MaxRoomPreparationRetryDelayMs = 5000;
        /// <summary>The default agent profile for Mode C device-initiated calls: <c>call</c>, the Environment's realtime Agent,
        /// the one profile OneSay offers. The service refuses any other profile with <c>resource_not_found</c>.</summary>
        public const string DefaultDeviceAgentProfile = "call";

        private const int GuestSecretLength = 43;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly OneSayEnvironment _environment;
        private readonly IOneSayHttpTransport _transport;
        private readonly bool _ownsTransport;
        private readonly Func<TimeSpan, CancellationToken, Task> _sleepAsync;
        private readonly Func<string> _idempotencyKeyGenerator;

        // Guest non-secret configuration (secrets stay solely in zeroizable byte[] buffers below).
        private readonly string? _displayName;
        private readonly VisitorContentConsentDecisionInput? _visitorContentConsent;
        private readonly string? _protocolDigest;

        // Authenticated mode fields.
        private readonly OneSayControlClient? _control;
        private readonly string? _roomId;
        private readonly string? _appSessionId;
        private readonly string? _delegationId;
        private readonly string? _mediaEncryption;
        private readonly string? _microphoneSourceId;
        private readonly RTCConnectionAgentOptions? _agent;

        // Device mode fields.
        private readonly string? _deviceId;
        private readonly string _agentProfile;
        private readonly string? _sourceId;
        private readonly OneSayTokenProvider? _deviceAccessTokenProvider;

        private readonly string? _initialIdempotencyKey;

        private readonly object _gate = new object();
        private readonly HashSet<CancellationTokenSource> _activeRequests = new HashSet<CancellationTokenSource>();
        private byte[] _joinSecretBuf;
        private byte[] _rejoinSecretBuf;
        private bool _cleared;
        private long _clearEpoch;
        private bool _usedInitialKey;
        private OneSayAdmissionSnapshot? _lastAdmission;

        private OneSayTokenSource(
            OneSayTokenSourceMode mode,
            OneSayEnvironment? environment,
            IOneSayHttpTransport? transport,
            Func<TimeSpan, CancellationToken, Task>? sleepAsync,
            Func<string>? idempotencyKeyGenerator,
            string? joinSecret,
            string? displayName,
            string? rejoinSecret,
            VisitorContentConsentDecisionInput? visitorContentConsent,
            string? protocolDigest,
            OneSayControlClient? control,
            string? roomId,
            string? appSessionId,
            string? delegationId,
            string? mediaEncryption,
            string? microphoneSourceId,
            RTCConnectionAgentOptions? agent,
            string? deviceId,
            string? agentProfile,
            string? sourceId,
            OneSayTokenProvider? deviceAccessTokenProvider,
            string? idempotencyKey)
        {
            Mode = mode;
            _environment = environment ?? OneSayEnvironment.Production;
            if (transport is null)
            {
                _transport = new OneSayHttpClientTransport();
                _ownsTransport = true;
            }
            else
            {
                _transport = transport;
                _ownsTransport = false;
            }
            _sleepAsync = sleepAsync ?? ((delay, ct) => Task.Delay(delay, ct));
            _idempotencyKeyGenerator = idempotencyKeyGenerator ?? (() => OneSayIdempotency.GenerateIdempotencyKey());

            _displayName = displayName;
            _visitorContentConsent = visitorContentConsent;
            _protocolDigest = protocolDigest;

            _control = control;
            _roomId = roomId;
            _appSessionId = appSessionId;
            _delegationId = delegationId;
            _mediaEncryption = mediaEncryption;
            _microphoneSourceId = microphoneSourceId;
            _agent = agent;

            _deviceId = deviceId;
            _agentProfile = string.IsNullOrEmpty(agentProfile) ? DefaultDeviceAgentProfile : agentProfile;
            _sourceId = sourceId;
            _deviceAccessTokenProvider = deviceAccessTokenProvider;
            _initialIdempotencyKey = idempotencyKey;

            _joinSecretBuf = joinSecret is not null ? EncodeStrictUtf8OrInvalidInput(joinSecret, nameof(joinSecret)) : Array.Empty<byte>();
            _rejoinSecretBuf = rejoinSecret is not null ? EncodeStrictUtf8OrInvalidInput(rejoinSecret, nameof(rejoinSecret)) : Array.Empty<byte>();
        }

        public OneSayTokenSourceMode Mode { get; }

        internal OneSayControlClient? AuthenticatedControlClient => _control;
        internal OneSayEnvironment Environment => _environment;
        internal IOneSayHttpTransport Transport => _transport;
        internal string? DeviceId => _deviceId;
        internal OneSayTokenProvider? DeviceAccessTokenProvider => _deviceAccessTokenProvider;

        public bool IsCleared
        {
            get
            {
                lock (_gate)
                {
                    return _cleared;
                }
            }
        }

        public bool HasCachedRejoinSecret
        {
            get
            {
                lock (_gate)
                {
                    return !_cleared && _rejoinSecretBuf.Length > 0;
                }
            }
        }

        public OneSayAdmissionSnapshot? LastAdmission
        {
            get
            {
                lock (_gate)
                {
                    return _lastAdmission;
                }
            }
        }

        /// <summary>The media encryption mode this source requests at admission (for example <c>"e2ee"</c>), or null.</summary>
        public string? MediaEncryption => _mediaEncryption;

        /// <summary>Mode A: Anonymous shareable Agent Call Link (POST /v1/agent-calls/join).</summary>
        public static OneSayTokenSource CreateGuest(
            string joinSecret,
            string displayName,
            OneSayEnvironment? environment = null,
            string? rejoinSecret = null,
            VisitorContentConsentDecisionInput? visitorContentConsent = null,
            string? protocolDigest = null,
            string? idempotencyKey = null,
            IOneSayHttpTransport? transport = null,
            Func<TimeSpan, CancellationToken, Task>? sleepAsync = null,
            Func<string>? idempotencyKeyGenerator = null)
        {
            return new OneSayTokenSource(
                mode: OneSayTokenSourceMode.Guest,
                environment: environment ?? OneSayEnvironment.Production,
                transport: transport,
                sleepAsync: sleepAsync,
                idempotencyKeyGenerator: idempotencyKeyGenerator,
                joinSecret: joinSecret,
                displayName: displayName,
                rejoinSecret: rejoinSecret,
                visitorContentConsent: visitorContentConsent,
                protocolDigest: protocolDigest,
                control: null,
                roomId: null,
                appSessionId: null,
                delegationId: null,
                mediaEncryption: null,
                microphoneSourceId: null,
                agent: null,
                deviceId: null,
                agentProfile: null,
                sourceId: null,
                deviceAccessTokenProvider: null,
                idempotencyKey: idempotencyKey);
        }

        /// <summary>Mode B: Authenticated Room admission (POST /v1/rtc/connections with HTTP 202 polling).</summary>
        public static OneSayTokenSource CreateAuthenticated(
            OneSayControlClient control,
            string roomId,
            string appSessionId,
            string? delegationId = null,
            string? mediaEncryption = null,
            string? microphoneSourceId = null,
            RTCConnectionAgentOptions? agent = null,
            string? idempotencyKey = null,
            Func<TimeSpan, CancellationToken, Task>? sleepAsync = null,
            Func<string>? idempotencyKeyGenerator = null)
        {
            if (control is null)
            {
                throw new ArgumentNullException(nameof(control));
            }
            return new OneSayTokenSource(
                mode: OneSayTokenSourceMode.Authenticated,
                environment: control.Environment,
                transport: control.Transport,
                sleepAsync: sleepAsync,
                idempotencyKeyGenerator: idempotencyKeyGenerator,
                joinSecret: null,
                displayName: null,
                rejoinSecret: null,
                visitorContentConsent: null,
                protocolDigest: null,
                control: control,
                roomId: roomId,
                appSessionId: appSessionId,
                delegationId: delegationId,
                mediaEncryption: mediaEncryption,
                microphoneSourceId: microphoneSourceId,
                agent: agent,
                deviceId: null,
                agentProfile: null,
                sourceId: null,
                deviceAccessTokenProvider: null,
                idempotencyKey: idempotencyKey);
        }

        /// <summary>Mode C: Device-initiated Agent Call (POST /v1/devices/{device_id}/agent-calls; zero OneSay-Registry-Digest).</summary>
        public static OneSayTokenSource CreateDevice(
            string deviceId,
            OneSayTokenProvider deviceAccessTokenProvider,
            OneSayEnvironment? environment = null,
            string agentProfile = DefaultDeviceAgentProfile,
            string? sourceId = null,
            string? idempotencyKey = null,
            IOneSayHttpTransport? transport = null,
            Func<TimeSpan, CancellationToken, Task>? sleepAsync = null,
            Func<string>? idempotencyKeyGenerator = null)
        {
            return new OneSayTokenSource(
                mode: OneSayTokenSourceMode.Device,
                environment: environment ?? OneSayEnvironment.Production,
                transport: transport,
                sleepAsync: sleepAsync,
                idempotencyKeyGenerator: idempotencyKeyGenerator,
                joinSecret: null,
                displayName: null,
                rejoinSecret: null,
                visitorContentConsent: null,
                protocolDigest: null,
                control: null,
                roomId: null,
                appSessionId: null,
                delegationId: null,
                mediaEncryption: null,
                microphoneSourceId: null,
                agent: null,
                deviceId: deviceId,
                agentProfile: agentProfile,
                sourceId: sourceId,
                deviceAccessTokenProvider: deviceAccessTokenProvider,
                idempotencyKey: idempotencyKey);
        }

        /// <summary>Immediately zeroizes in-memory secret buffers, cancels in-flight requests, and blocks late write-backs.</summary>
        public void ClearSecrets()
        {
            List<CancellationTokenSource> toCancel;
            lock (_gate)
            {
                _cleared = true;
                _clearEpoch++;
                ZeroizeBuffer(ref _joinSecretBuf);
                ZeroizeBuffer(ref _rejoinSecretBuf);
                _lastAdmission = null;
                toCancel = new List<CancellationTokenSource>(_activeRequests);
                _activeRequests.Clear();
            }
            for (int i = 0; i < toCancel.Count; i++)
            {
                try
                {
                    toCancel[i].Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        public void Dispose()
        {
            ClearSecrets();
            if (_ownsTransport && _transport is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        /// <summary>Fetches fresh pre-join RTC credentials for stock LiveKit Room.Connect().</summary>
        public Task<OneSayConnectionMaterial> FetchAsync(
            string? participantName = null,
            CancellationToken cancellationToken = default)
        {
            long epoch = AssertNotCleared(null);
            switch (Mode)
            {
                case OneSayTokenSourceMode.Guest:
                    return FetchGuestAsync(epoch, participantName, cancellationToken);
                case OneSayTokenSourceMode.Authenticated:
                    return FetchAuthenticatedAsync(epoch, participantName, cancellationToken);
                case OneSayTokenSourceMode.Device:
                    return FetchDeviceAsync(epoch, participantName, cancellationToken);
                default:
                    throw OneSayException.InvalidInput($"Unsupported OneSayTokenSource mode '{Mode}'.");
            }
        }

        /// <summary>Grants visitor content delivery consent using the guest token source's in-memory seat secrets.</summary>
        public async Task<VisitorContentConsentResource> GrantVisitorContentConsentAsync(
            string? noticeVersion = null,
            string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            long epoch = AssertNotCleared(null);
            if (Mode != OneSayTokenSourceMode.Guest)
            {
                throw OneSayException.InvalidInput("GrantVisitorContentConsentAsync is only available in guest mode.");
            }
            string joinSecret;
            string rejoinSecret;
            lock (_gate)
            {
                if (_cleared || _clearEpoch != epoch)
                {
                    throw OneSayException.Cancelled();
                }
                if (_joinSecretBuf.Length == 0 || _rejoinSecretBuf.Length == 0)
                {
                    throw new OneSayException(
                        code: OneSayErrorCode.ResourceStateInvalid,
                        errorMessage: "Guest seat secrets are unavailable; join the call before mutating visitor consent.",
                        errorType: "sdk.guest_secrets_unavailable",
                        retryable: false);
                }
                joinSecret = StrictUtf8.GetString(_joinSecretBuf);
                rejoinSecret = StrictUtf8.GetString(_rejoinSecretBuf);
            }

            string key = ResolveRequestKey(idempotencyKey);
            var req = new VisitorConsentRequest(joinSecret, rejoinSecret, noticeVersion);
            var client = new OneSayControlClient(environment: _environment, transport: _transport);
            OneSayResponse<VisitorContentConsentResource> resp = await RunTrackedAsync(
                ct => client.GrantVisitorContentConsentAsync(req, idempotencyKey: key, protocolDigest: _protocolDigest, cancellationToken: ct),
                epoch,
                cancellationToken).ConfigureAwait(false);

            AssertNotCleared(epoch);
            UpdateAdmissionConsent(resp.Value, epoch);
            return resp.Value;
        }

        /// <summary>Withdraws visitor content delivery consent using in-memory seat secrets (zero notice_version).</summary>
        public async Task<VisitorContentConsentResource> WithdrawVisitorContentConsentAsync(
            string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            long epoch = AssertNotCleared(null);
            if (Mode != OneSayTokenSourceMode.Guest)
            {
                throw OneSayException.InvalidInput("WithdrawVisitorContentConsentAsync is only available in guest mode.");
            }
            string joinSecret;
            string rejoinSecret;
            lock (_gate)
            {
                if (_cleared || _clearEpoch != epoch)
                {
                    throw OneSayException.Cancelled();
                }
                if (_joinSecretBuf.Length == 0 || _rejoinSecretBuf.Length == 0)
                {
                    throw new OneSayException(
                        code: OneSayErrorCode.ResourceStateInvalid,
                        errorMessage: "Guest seat secrets are unavailable; join the call before withdrawing visitor consent.",
                        errorType: "sdk.guest_secrets_unavailable",
                        retryable: false);
                }
                joinSecret = StrictUtf8.GetString(_joinSecretBuf);
                rejoinSecret = StrictUtf8.GetString(_rejoinSecretBuf);
            }

            string key = ResolveRequestKey(idempotencyKey);
            var req = new VisitorConsentWithdrawRequest(joinSecret, rejoinSecret);
            var client = new OneSayControlClient(environment: _environment, transport: _transport);
            OneSayResponse<VisitorContentConsentResource> resp = await RunTrackedAsync(
                ct => client.WithdrawVisitorContentConsentAsync(req, idempotencyKey: key, protocolDigest: _protocolDigest, cancellationToken: ct),
                epoch,
                cancellationToken).ConfigureAwait(false);

            AssertNotCleared(epoch);
            UpdateAdmissionConsent(resp.Value, epoch);
            return resp.Value;
        }

        private async Task<OneSayConnectionMaterial> FetchGuestAsync(
            long epoch,
            string? participantNameOverride,
            CancellationToken cancellationToken)
        {
            AssertNotCleared(epoch);
            string resolvedDisplayName = ValidateDisplayName(participantNameOverride ?? _displayName ?? string.Empty);

            string joinSecret;
            string? currentRejoin;
            lock (_gate)
            {
                if (_cleared || _clearEpoch != epoch)
                {
                    throw OneSayException.Cancelled();
                }
                joinSecret = _joinSecretBuf.Length > 0 ? StrictUtf8.GetString(_joinSecretBuf) : string.Empty;
                currentRejoin = _rejoinSecretBuf.Length > 0 ? StrictUtf8.GetString(_rejoinSecretBuf) : null;
            }

            if (!IsValidGuestSecret(joinSecret))
            {
                throw OneSayException.InvalidInput("joinSecret must be a 43-character URL-safe token ([A-Za-z0-9_-]).");
            }
            if (currentRejoin is not null && !IsValidGuestSecret(currentRejoin))
            {
                throw OneSayException.InvalidInput("rejoinSecret must be a 43-character URL-safe token ([A-Za-z0-9_-]).");
            }

            bool isReconnect = currentRejoin is not null;
            string requestKey = NextIdempotencyKey(isDelegated: false);
            var joinReq = new AgentCallJoinRequest(
                joinSecret: joinSecret,
                displayName: resolvedDisplayName,
                rejoinSecret: currentRejoin,
                visitorContentConsent: isReconnect ? null : _visitorContentConsent);

            var client = new OneSayControlClient(environment: _environment, transport: _transport);
            OneSayResponse<AgentCallJoinResource> resp = await RunTrackedAsync(
                ct => client.JoinAgentCallAsync(joinReq, idempotencyKey: requestKey, protocolDigest: _protocolDigest, cancellationToken: ct),
                epoch,
                cancellationToken).ConfigureAwait(false);

            AssertNotCleared(epoch);

            AgentCallJoinResource resource = resp.Value;
            if (string.IsNullOrEmpty(resource.RoomId))
            {
                throw OneSayException.ResponseInvalid(
                    "Guest admission response is missing room_id.",
                    resp.StatusCode,
                    resp.RequestId);
            }
            if (!IsAdmittedConnectionState(resource.State) || resource.RevokedAt is not null)
            {
                throw OneSayException.ResponseInvalid(
                    $"Guest admission returned non-connectable connection state '{resource.State}'.",
                    resp.StatusCode,
                    resp.RequestId);
            }

            (string serverUrl, string participantToken) = ValidateConnectionMaterial(
                resource.ConnectionMaterial,
                resp.StatusCode,
                resp.RequestId);

            if (resource.RejoinSecret is not null && !IsValidGuestSecret(resource.RejoinSecret))
            {
                throw OneSayException.ResponseInvalid(
                    "Guest admission returned a malformed rejoin_secret.",
                    resp.StatusCode,
                    resp.RequestId);
            }

            OneSayVisitorConsentSnapshot? consentSnapshot =
                OneSayVisitorConsentSnapshot.Parse(resource.ContentConsentState, resource.ContentConsentEpoch)
                ?? OneSayVisitorConsentSnapshot.ParseFromJwtClaims(participantToken);

            var admission = new OneSayAdmissionSnapshot(
                roomId: resource.RoomId,
                connectionId: resource.ConnectionId,
                participantId: resource.ParticipantId,
                agentCallLinkId: resource.AgentCallLinkId,
                connectionGeneration: resource.ConnectionGeneration,
                consent: consentSnapshot,
                capabilities: resource.Capabilities,
                microphonePublicationId: resource.MicrophonePublication.PublicationId);

            byte[]? newRejoinBytes = resource.RejoinSecret is not null
                ? EncodeStrictUtf8OrInvalidInput(resource.RejoinSecret, "rejoin_secret")
                : null;

            lock (_gate)
            {
                if (_cleared || _clearEpoch != epoch)
                {
                    if (newRejoinBytes is not null)
                    {
                        CryptographicOperations.ZeroMemory(newRejoinBytes);
                    }
                    throw OneSayException.Cancelled();
                }
                if (newRejoinBytes is not null)
                {
                    ZeroizeBuffer(ref _rejoinSecretBuf);
                    _rejoinSecretBuf = newRejoinBytes;
                }
                _lastAdmission = admission;
            }

            return new OneSayConnectionMaterial(
                serverUrl: serverUrl,
                participantToken: participantToken,
                participantName: resolvedDisplayName,
                roomName: resource.RoomId,
                admission: admission);
        }

        private async Task<OneSayConnectionMaterial> FetchAuthenticatedAsync(
            long epoch,
            string? participantNameOverride,
            CancellationToken cancellationToken)
        {
            AssertNotCleared(epoch);
            if (_control is null || string.IsNullOrEmpty(_roomId) || string.IsNullOrEmpty(_appSessionId))
            {
                throw OneSayException.InvalidInput("control, roomId, and appSessionId must be provided.");
            }

            bool isDelegated = _delegationId is not null;
            if (isDelegated && _initialIdempotencyKey is null)
            {
                throw OneSayException.InvalidInput(
                    "Delegated RTC connections require an explicit Consent-bound idempotencyKey.");
            }

            string baseKey = NextIdempotencyKey(isDelegated);
            var payload = new RTCConnectionCreateRequest(
                roomId: _roomId,
                appSessionId: _appSessionId,
                mediaEncryption: _mediaEncryption,
                microphoneSourceId: _microphoneSourceId,
                agent: _agent);

            string currentKey = baseKey;
            for (int attempt = 0; attempt <= MaxRoomPreparationAttempts; attempt++)
            {
                AssertNotCleared(epoch);
                OneSayResponse<OneSayRtcConnectionCreateResult> resp = await RunTrackedAsync(
                    ct => _control.CreateRtcConnectionAsync(
                        payload,
                        idempotencyKey: currentKey,
                        delegationId: _delegationId,
                        cancellationToken: ct),
                    epoch,
                    cancellationToken).ConfigureAwait(false);

                AssertNotCleared(epoch);

                OneSayRtcConnectionCreateResult result = resp.Value;
                if (result.Admitted is not null)
                {
                    RTCConnectionAdmissionResource resource = result.Admitted;
                    if (!string.Equals(resource.RoomId, _roomId, StringComparison.Ordinal))
                    {
                        throw OneSayException.ResponseInvalid(
                            "RTC connection admission targeted a different room.",
                            resp.StatusCode,
                            resp.RequestId);
                    }
                    if (!string.Equals(resource.AppSessionId, _appSessionId, StringComparison.Ordinal))
                    {
                        throw OneSayException.ResponseInvalid(
                            "RTC connection admission targeted a different application session.",
                            resp.StatusCode,
                            resp.RequestId);
                    }
                    if (!IsAdmittedConnectionState(resource.State) || resource.RevokedAt is not null)
                    {
                        throw OneSayException.ResponseInvalid(
                            $"RTC connection admission returned non-connectable state '{resource.State}'.",
                            resp.StatusCode,
                            resp.RequestId);
                    }

                    (string serverUrl, string participantToken) = ValidateConnectionMaterial(
                        resource.ConnectionMaterial,
                        resp.StatusCode,
                        resp.RequestId);

                    var admission = new OneSayAdmissionSnapshot(
                        roomId: resource.RoomId,
                        connectionId: resource.ConnectionId,
                        participantId: resource.ParticipantId,
                        connectionGeneration: resource.ConnectionGeneration,
                        consent: OneSayVisitorConsentSnapshot.ParseFromJwtClaims(participantToken),
                        capabilities: resource.Capabilities,
                        microphonePublicationId: resource.MicrophonePublication?.PublicationId);

                    lock (_gate)
                    {
                        if (_cleared || _clearEpoch != epoch)
                        {
                            throw OneSayException.Cancelled();
                        }
                        _lastAdmission = admission;
                    }

                    return new OneSayConnectionMaterial(
                        serverUrl: serverUrl,
                        participantToken: participantToken,
                        participantName: participantNameOverride,
                        roomName: resource.RoomId,
                        admission: admission);
                }

                RTCRoomPreparationAcceptedResource? prep = result.Preparing;
                if (prep is null)
                {
                    throw OneSayException.ResponseInvalid(
                        "RTC connection response contained neither admission nor room preparation payload.",
                        resp.StatusCode,
                        resp.RequestId);
                }
                if (!string.Equals(prep.RoomId, _roomId, StringComparison.Ordinal))
                {
                    throw OneSayException.ResponseInvalid(
                        "RTC room preparation response targeted a different room.",
                        resp.StatusCode,
                        resp.RequestId);
                }
                if (!string.Equals(prep.State, "preparing", StringComparison.Ordinal) || prep.RetryAfterMs < 1)
                {
                    throw OneSayException.ResponseInvalid(
                        "RTC room preparation response has invalid state or retry_after_ms.",
                        resp.StatusCode,
                        resp.RequestId);
                }

                int clampedMs = Math.Min(prep.RetryAfterMs, MaxRoomPreparationRetryDelayMs);
                if (isDelegated || attempt >= MaxRoomPreparationAttempts)
                {
                    throw new OneSayException(
                        code: OneSayErrorCode.ServiceUnavailable,
                        errorMessage: isDelegated
                            ? "Room is preparing; delegated connection requires a fresh Consent-bound retry."
                            : "Room preparation did not complete within maximum retry attempts.",
                        errorType: "sdk.rtc_room_preparing",
                        requestId: resp.RequestId,
                        httpStatus: resp.StatusCode,
                        retryAfterMs: clampedMs,
                        retryable: true);
                }

                string nextKey;
                try
                {
                    nextKey = OneSayIdempotency.DeriveRoomPreparationKey(baseKey, attempt + 1);
                }
                catch (OneSayException ex)
                {
                    throw new OneSayException(
                        code: OneSayErrorCode.ServiceUnavailable,
                        errorMessage: "Room is preparing; retry with a shorter idempotency key.",
                        errorType: "sdk.rtc_room_preparing",
                        requestId: resp.RequestId,
                        httpStatus: resp.StatusCode,
                        retryAfterMs: clampedMs,
                        retryable: true,
                        innerException: ex);
                }

                currentKey = nextKey;
                await RunTrackedAsync(
                    async ct =>
                    {
                        await _sleepAsync(TimeSpan.FromMilliseconds(clampedMs), ct).ConfigureAwait(false);
                        return true;
                    },
                    epoch,
                    cancellationToken).ConfigureAwait(false);
                AssertNotCleared(epoch);
            }

            throw new OneSayException(
                code: OneSayErrorCode.ServiceUnavailable,
                errorMessage: "Room preparation did not complete.",
                errorType: "sdk.rtc_room_preparing",
                retryable: true);
        }

        private async Task<OneSayConnectionMaterial> FetchDeviceAsync(
            long epoch,
            string? participantNameOverride,
            CancellationToken cancellationToken)
        {
            AssertNotCleared(epoch);
            if (string.IsNullOrEmpty(_deviceId))
            {
                throw OneSayException.InvalidInput("deviceId must not be empty.");
            }
            string trimmedProfile = _agentProfile.Trim();
            if (trimmedProfile.Length == 0)
            {
                throw OneSayException.InvalidInput("agentProfile must not be empty.");
            }
            if (_deviceAccessTokenProvider is null)
            {
                throw OneSayException.InvalidInput("deviceAccessTokenProvider must be provided.");
            }

            string baseKey = NextIdempotencyKey(isDelegated: false);
            // Device client carries zero contractProtocol/registryDigest; OneSayControlClient enforces zero OneSay-Registry-Digest.
            var client = new OneSayControlClient(
                environment: _environment,
                tokenProvider: _deviceAccessTokenProvider,
                transport: _transport);
            var req = new DeviceAgentCallStartRequest(trimmedProfile, _sourceId);

            string currentKey = baseKey;
            string? preparingRoomId = null;
            for (int attempt = 0; attempt <= MaxRoomPreparationAttempts; attempt++)
            {
                AssertNotCleared(epoch);
                OneSayResponse<OneSayDeviceAgentCallStartResult> resp = await RunTrackedAsync(
                    ct => client.StartDeviceAgentCallAsync(_deviceId, req, idempotencyKey: currentKey, cancellationToken: ct),
                    epoch,
                    cancellationToken).ConfigureAwait(false);

                AssertNotCleared(epoch);

                OneSayDeviceAgentCallStartResult result = resp.Value;
                if (result.Started is not null)
                {
                    DeviceAgentCallResource resource = result.Started;
                    if (string.IsNullOrEmpty(resource.RoomId))
                    {
                        throw OneSayException.ResponseInvalid(
                            "Device agent call response is missing room_id.",
                            resp.StatusCode,
                            resp.RequestId);
                    }
                    if (!string.Equals(resource.Connection.RoomId, resource.RoomId, StringComparison.Ordinal))
                    {
                        throw OneSayException.ResponseInvalid(
                            "Device agent call connection.room_id does not match room_id.",
                            resp.StatusCode,
                            resp.RequestId);
                    }
                    if (preparingRoomId is not null
                        && !string.Equals(resource.RoomId, preparingRoomId, StringComparison.Ordinal))
                    {
                        throw OneSayException.ResponseInvalid(
                            "Device agent call admission targeted a different room than preparation.",
                            resp.StatusCode,
                            resp.RequestId);
                    }
                    if (!IsAdmittedConnectionState(resource.Connection.State) || resource.Connection.RevokedAt is not null)
                    {
                        throw OneSayException.ResponseInvalid(
                            $"Device agent call returned non-connectable state '{resource.Connection.State}'.",
                            resp.StatusCode,
                            resp.RequestId);
                    }

                    (string serverUrl, string participantToken) = ValidateConnectionMaterial(
                        resource.Connection.ConnectionMaterial,
                        resp.StatusCode,
                        resp.RequestId);

                    var admission = new OneSayAdmissionSnapshot(
                        roomId: resource.RoomId,
                        connectionId: resource.Connection.ConnectionId,
                        participantId: resource.Connection.ParticipantId,
                        connectionGeneration: resource.Connection.ConnectionGeneration,
                        consent: OneSayVisitorConsentSnapshot.ParseFromJwtClaims(participantToken),
                        capabilities: resource.Connection.Capabilities,
                        microphonePublicationId: resource.Publication.PublicationId);

                    lock (_gate)
                    {
                        if (_cleared || _clearEpoch != epoch)
                        {
                            throw OneSayException.Cancelled();
                        }
                        _lastAdmission = admission;
                    }

                    return new OneSayConnectionMaterial(
                        serverUrl: serverUrl,
                        participantToken: participantToken,
                        participantName: participantNameOverride,
                        roomName: resource.RoomId,
                        admission: admission);
                }

                RTCRoomPreparationAcceptedResource? prep = result.Preparing;
                if (prep is null)
                {
                    throw OneSayException.ResponseInvalid(
                        "Device agent call response contained neither started call nor preparation payload.",
                        resp.StatusCode,
                        resp.RequestId);
                }
                if (string.IsNullOrEmpty(prep.RoomId))
                {
                    throw OneSayException.ResponseInvalid(
                        "Device room preparation response is missing room_id.",
                        resp.StatusCode,
                        resp.RequestId);
                }
                if (preparingRoomId is not null
                    && !string.Equals(prep.RoomId, preparingRoomId, StringComparison.Ordinal))
                {
                    throw OneSayException.ResponseInvalid(
                        "Device room preparation response changed room_id across retries.",
                        resp.StatusCode,
                        resp.RequestId);
                }
                if (!string.Equals(prep.State, "preparing", StringComparison.Ordinal) || prep.RetryAfterMs < 1)
                {
                    throw OneSayException.ResponseInvalid(
                        "Device room preparation response has invalid state or retry_after_ms.",
                        resp.StatusCode,
                        resp.RequestId);
                }

                preparingRoomId = prep.RoomId;
                int clampedMs = Math.Min(prep.RetryAfterMs, MaxRoomPreparationRetryDelayMs);
                if (attempt >= MaxRoomPreparationAttempts)
                {
                    throw new OneSayException(
                        code: OneSayErrorCode.ServiceUnavailable,
                        errorMessage: "Device room preparation did not complete within maximum retry attempts.",
                        errorType: "sdk.rtc_room_preparing",
                        requestId: resp.RequestId,
                        httpStatus: resp.StatusCode,
                        retryAfterMs: clampedMs,
                        retryable: true);
                }

                string nextKey;
                try
                {
                    nextKey = OneSayIdempotency.DeriveRoomPreparationKey(baseKey, attempt + 1);
                }
                catch (OneSayException ex)
                {
                    throw new OneSayException(
                        code: OneSayErrorCode.ServiceUnavailable,
                        errorMessage: "Device room is preparing; retry with a shorter idempotency key.",
                        errorType: "sdk.rtc_room_preparing",
                        requestId: resp.RequestId,
                        httpStatus: resp.StatusCode,
                        retryAfterMs: clampedMs,
                        retryable: true,
                        innerException: ex);
                }

                currentKey = nextKey;
                await RunTrackedAsync(
                    async ct =>
                    {
                        await _sleepAsync(TimeSpan.FromMilliseconds(clampedMs), ct).ConfigureAwait(false);
                        return true;
                    },
                    epoch,
                    cancellationToken).ConfigureAwait(false);
                AssertNotCleared(epoch);
            }

            throw new OneSayException(
                code: OneSayErrorCode.ServiceUnavailable,
                errorMessage: "Device room preparation did not complete.",
                errorType: "sdk.rtc_room_preparing",
                retryable: true);
        }

        private long AssertNotCleared(long? expectedEpoch)
        {
            lock (_gate)
            {
                if (_cleared || (expectedEpoch.HasValue && _clearEpoch != expectedEpoch.Value))
                {
                    throw OneSayException.Cancelled();
                }
                return _clearEpoch;
            }
        }

        private async Task<T> RunTrackedAsync<T>(
            Func<CancellationToken, Task<T>> action,
            long epoch,
            CancellationToken callerToken)
        {
            AssertNotCleared(epoch);
            using (var clearCts = new CancellationTokenSource())
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken, clearCts.Token))
            {
                lock (_gate)
                {
                    if (_cleared || _clearEpoch != epoch)
                    {
                        throw OneSayException.Cancelled();
                    }
                    _activeRequests.Add(clearCts);
                }

                try
                {
                    T result = await action(linkedCts.Token).ConfigureAwait(false);
                    AssertNotCleared(epoch);
                    return result;
                }
                catch (OperationCanceledException ex)
                {
                    bool clearedCancel;
                    lock (_gate)
                    {
                        clearedCancel = _cleared || _clearEpoch != epoch || clearCts.IsCancellationRequested;
                    }
                    if (clearedCancel)
                    {
                        throw OneSayException.Cancelled(innerException: ex);
                    }
                    throw;
                }
                catch (Exception ex)
                {
                    bool clearedCancel;
                    lock (_gate)
                    {
                        clearedCancel = _cleared || _clearEpoch != epoch || clearCts.IsCancellationRequested;
                    }
                    if (clearedCancel)
                    {
                        throw OneSayException.Cancelled(innerException: ex);
                    }
                    throw;
                }
                finally
                {
                    lock (_gate)
                    {
                        _activeRequests.Remove(clearCts);
                    }
                }
            }
        }

        private static byte[] EncodeStrictUtf8OrInvalidInput(string value, string paramName)
        {
            try
            {
                return StrictUtf8.GetBytes(value);
            }
            catch (EncoderFallbackException ex)
            {
                throw OneSayException.InvalidInput(
                    $"{paramName} contains invalid UTF-16 surrogate characters.",
                    innerException: ex);
            }
        }

        private string NextIdempotencyKey(bool isDelegated)
        {
            string? initialKey;
            bool firstUse;
            lock (_gate)
            {
                firstUse = !_usedInitialKey;
                initialKey = _initialIdempotencyKey;
                if (firstUse)
                {
                    _usedInitialKey = true;
                }
            }
            if (firstUse)
            {
                return initialKey is not null
                    ? OneSayIdempotency.ValidateIdempotencyKey(initialKey)
                    : OneSayIdempotency.ValidateIdempotencyKey(_idempotencyKeyGenerator());
            }
            if (isDelegated && initialKey is not null)
            {
                return OneSayIdempotency.ValidateIdempotencyKey(initialKey);
            }
            return OneSayIdempotency.ValidateIdempotencyKey(_idempotencyKeyGenerator());
        }

        private string ResolveRequestKey(string? explicitKey)
        {
            return explicitKey is not null
                ? OneSayIdempotency.ValidateIdempotencyKey(explicitKey)
                : OneSayIdempotency.ValidateIdempotencyKey(_idempotencyKeyGenerator());
        }

        private void UpdateAdmissionConsent(VisitorContentConsentResource resource, long epoch)
        {
            OneSayVisitorConsentSnapshot? nextConsent = OneSayVisitorConsentSnapshot.Parse(resource.State, resource.ConsentEpoch);
            if (nextConsent is null)
            {
                return;
            }
            lock (_gate)
            {
                if (_cleared || _clearEpoch != epoch || _lastAdmission is null)
                {
                    return;
                }
                OneSayAdmissionSnapshot existing = _lastAdmission;
                var reducer = new OneSayConsentReducer(existing.Consent);
                if (reducer.Apply(nextConsent))
                {
                    _lastAdmission = new OneSayAdmissionSnapshot(
                        roomId: existing.RoomId,
                        connectionId: existing.ConnectionId,
                        participantId: existing.ParticipantId,
                        agentCallLinkId: existing.AgentCallLinkId,
                        connectionGeneration: existing.ConnectionGeneration,
                        consent: reducer.Current,
                        capabilities: existing.Capabilities,
                        microphonePublicationId: existing.MicrophonePublicationId);
                }
            }
        }

        private static void ZeroizeBuffer(ref byte[] buffer)
        {
            if (buffer.Length > 0)
            {
                CryptographicOperations.ZeroMemory(buffer);
                buffer = Array.Empty<byte>();
            }
        }

        private static bool IsUrlSafeChar(char ch)
        {
            return (ch >= '0' && ch <= '9')
                || (ch >= 'A' && ch <= 'Z')
                || (ch >= 'a' && ch <= 'z')
                || ch == '-'
                || ch == '_';
        }

        private static bool IsValidGuestSecret(string value)
        {
            if (value.Length != GuestSecretLength)
            {
                return false;
            }
            for (int i = 0; i < value.Length; i++)
            {
                if (!IsUrlSafeChar(value[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static string ValidateDisplayName(string displayName)
        {
            if (displayName is null)
            {
                throw OneSayException.InvalidInput("displayName must be a non-empty string.");
            }
            if (displayName.Trim().Length == 0 || displayName.Length > 64)
            {
                throw OneSayException.InvalidInput("displayName must be 1 to 64 printable characters.");
            }
            for (int i = 0; i < displayName.Length; i++)
            {
                char ch = displayName[i];
                if (ch < 0x20 || ch == 0x7F)
                {
                    throw OneSayException.InvalidInput("displayName must not contain control characters.");
                }
            }
            return displayName;
        }

        private static bool IsAdmittedConnectionState(string state)
        {
            return string.Equals(state, "prepared", StringComparison.Ordinal)
                || string.Equals(state, "active", StringComparison.Ordinal);
        }

        private static bool IsValidThreeSegmentJwt(string token)
        {
            if (string.IsNullOrEmpty(token) || token.Length > 8192)
            {
                return false;
            }
            string[] segments = token.Split('.');
            if (segments.Length != 3)
            {
                return false;
            }
            for (int s = 0; s < 3; s++)
            {
                string seg = segments[s];
                if (seg.Length == 0)
                {
                    return false;
                }
                for (int i = 0; i < seg.Length; i++)
                {
                    if (!IsUrlSafeChar(seg[i]))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static (string ServerUrl, string ParticipantToken) ValidateConnectionMaterial(
            RTCConnectionMaterial material,
            int status,
            string? requestId)
        {
            if (!string.Equals(material.Type, "livekit.v1", StringComparison.Ordinal))
            {
                throw OneSayException.ResponseInvalid(
                    $"Unsupported RTC connection material type '{material.Type}'.",
                    status,
                    requestId);
            }
            string trimmedUrl = material.ServerUrl.Trim();
            if (trimmedUrl.Length == 0
                || trimmedUrl.Length > 2048
                || trimmedUrl.IndexOf('?') >= 0
                || trimmedUrl.IndexOf('#') >= 0)
            {
                throw OneSayException.ResponseInvalid(
                    "RTC connection material server_url is invalid.",
                    status,
                    requestId);
            }
            if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out Uri? parsed)
                || parsed is null
                || !parsed.IsAbsoluteUri
                || string.IsNullOrEmpty(parsed.Host)
                || !string.IsNullOrEmpty(parsed.UserInfo)
                || !string.IsNullOrEmpty(parsed.Query)
                || !string.IsNullOrEmpty(parsed.Fragment))
            {
                throw OneSayException.ResponseInvalid(
                    "RTC connection material server_url is invalid.",
                    status,
                    requestId);
            }
            int schemeSep = trimmedUrl.IndexOf("://", StringComparison.Ordinal);
            if (schemeSep <= 0)
            {
                throw OneSayException.ResponseInvalid(
                    "RTC connection material server_url is invalid.",
                    status,
                    requestId);
            }
            int pathStart = trimmedUrl.IndexOf('/', schemeSep + 3);
            string rawAuthority = pathStart < 0
                ? trimmedUrl.Substring(schemeSep + 3)
                : trimmedUrl.Substring(schemeSep + 3, pathStart - (schemeSep + 3));
            if (rawAuthority.IndexOf('@') >= 0)
            {
                throw OneSayException.ResponseInvalid(
                    "RTC connection material server_url is invalid.",
                    status,
                    requestId);
            }

            string scheme = parsed.Scheme.ToLowerInvariant();
            string rawHost = parsed.Host.ToLowerInvariant();
            string unbracketedHost = rawHost.StartsWith("[", StringComparison.Ordinal) && rawHost.EndsWith("]", StringComparison.Ordinal)
                ? rawHost.Substring(1, rawHost.Length - 2)
                : rawHost;
            string host = unbracketedHost.TrimEnd('.');
            bool isLoopback = string.Equals(host, "localhost", StringComparison.Ordinal)
                || string.Equals(host, "127.0.0.1", StringComparison.Ordinal)
                || string.Equals(host, "::1", StringComparison.Ordinal);

            if (!(string.Equals(scheme, "wss", StringComparison.Ordinal)
                || (string.Equals(scheme, "ws", StringComparison.Ordinal) && isLoopback)))
            {
                throw OneSayException.ResponseInvalid(
                    "RTC connection material server_url must use wss:// (or loopback ws://).",
                    status,
                    requestId);
            }

            // Deliberately never checks JWT expiry against local device wall clock:
            // livekit-server validates token expiry authoritatively.
            string token = material.AccessToken.Trim();
            if (!IsValidThreeSegmentJwt(token))
            {
                throw OneSayException.ResponseInvalid(
                    "RTC connection material access_token is not a valid 3-segment JWT.",
                    status,
                    requestId);
            }

            return (trimmedUrl, token);
        }
    }
}
